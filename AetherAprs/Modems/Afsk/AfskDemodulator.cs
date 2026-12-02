// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Models.Quantities;

using NWaves.Filters.Base;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// AFSK demodulator: converts a PCM float sample stream back into decoded AX.25
/// frames.
///
/// The signal is sliced into bit periods on a grid derived from the sample rate
/// and the caller's symbol rate. Each bit period is scored for mark and space
/// energy using a two-bin discrete Fourier transform at the caller's tone pair;
/// the larger bin selects the tone. Consecutive tones are NRZI-decoded (a tone
/// change is a 0, a held tone is a 1) and fed to an <see cref="HdlcDeframer"/>
/// that reassembles HDLC frames and verifies their CRC-16/X.25 FCS.
/// </summary>
/// <remarks>
/// The bit clock is recovered by <see cref="SymbolTimingLoop"/> from the tone
/// transitions rather than from a fixed sample grid, so a transmitter clock that
/// drifts against the capture clock is followed across the frame (ADR-0002). The
/// loop reports a bit boundary; the samples accumulated since the previous boundary
/// are scored as one bit.
///
/// The loop needs one soft value per sample whose sign is the current tone. Four
/// Hann-windowed tone kernels (mark and space, in phase and quadrature) are applied
/// as NWaves FIR filters (ADR-0035); comparing the two power pairs gives that soft
/// value, and the kernels' shared group delay is handed to the loop so a delayed
/// crossing is not mistaken for a timing error.
///
/// The NRZI reference tone before the first bit is mark, matching the
/// modulator's initial state, so the leading flag bit decodes correctly.
/// </remarks>
public sealed class AfskDemodulator
{
    private const double TwoPi = 2.0 * Math.PI;
    private const double SoftValueFloor = 1e-12;

    private readonly int _sampleRate;
    private readonly double _markFrequency;
    private readonly double _spaceFrequency;
    private readonly FirFilter _markInPhase;
    private readonly FirFilter _markQuadrature;
    private readonly FirFilter _spaceInPhase;
    private readonly FirFilter _spaceQuadrature;
    private readonly SymbolTimingLoop _timing;

    // Sample position within the current bit, used to phase the per-bit DFT.
    private int _sampleInBit;

    // Per-bit DFT accumulators (in-phase and quadrature at each tone).
    private double _markCos;
    private double _markSin;
    private double _spaceCos;
    private double _spaceSin;

    // NRZI decode state. The modulator starts on the mark tone and toggles on
    // a 0 bit, so the receiver's reference before the first bit is mark and
    // "tone changed" decodes to 0.
    private bool _previousToneMark = true;

    private readonly HdlcDeframer _deframer = new();

    /// <summary>
    /// Initializes a new instance of <see cref="AfskDemodulator"/>.
    /// </summary>
    /// <param name="sampleRate">The input sample rate.</param>
    /// <param name="profile">The mode profile supplying the tone pair and symbol rate.</param>
    public AfskDemodulator(SampleRate sampleRate, ModemProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        _sampleRate = sampleRate.Value;
        _markFrequency = profile.MarkFrequency.Value;
        _spaceFrequency = profile.SpaceFrequency.Value;

        double samplesPerBit = (double)sampleRate.Value / profile.Baud.Value;
        int window = Math.Max(8, (int)Math.Round(samplesPerBit));
        _markInPhase = new FirFilter(ToneKernel(window, _markFrequency, _sampleRate, quadrature: false));
        _markQuadrature = new FirFilter(ToneKernel(window, _markFrequency, _sampleRate, quadrature: true));
        _spaceInPhase = new FirFilter(ToneKernel(window, _spaceFrequency, _sampleRate, quadrature: false));
        _spaceQuadrature = new FirFilter(ToneKernel(window, _spaceFrequency, _sampleRate, quadrature: true));
        _timing = new SymbolTimingLoop(samplesPerBit, (window - 1) / 2.0);
    }

    /// <summary>Whether the symbol timing loop has locked onto the incoming signal.</summary>
    public bool Locked => _timing.Locked;

    /// <summary>The last symbol timing error, in bits, in the range ±0.5.</summary>
    public double TimingError => _timing.TimingError;

    /// <summary>
    /// Processes a block of PCM samples, returning any AX.25 frames decoded
    /// (data payload, FCS stripped). Trailing partial bits are buffered for
    /// the next call.
    /// </summary>
    /// <param name="samples">Mono PCM float samples.</param>
    /// <returns>The decoded frames, in order of completion.</returns>
    public IReadOnlyList<byte[]> Process(ReadOnlySpan<float> samples)
    {
        List<byte[]> frames = [];
        foreach (float sample in samples)
        {
            ProcessSample(sample, frames);
        }

        return frames;
    }

    /// <summary>
    /// Finalizes the last in-progress bit and returns any frame it completes.
    /// Call this once at the end of a capture so a frame whose trailing flag is
    /// the final bit is not dropped.
    /// </summary>
    /// <returns>Any frames completed by the final bit.</returns>
    public IReadOnlyList<byte[]> Flush()
    {
        List<byte[]> frames = [];
        if (_sampleInBit > 0)
        {
            FinalizeBit(frames);
            _sampleInBit = 0;
        }

        return frames;
    }

    /// <summary>
    /// Resets the demodulator and its internal deframer to a clean state.
    /// </summary>
    public void Reset()
    {
        _sampleInBit = 0;
        _markCos = 0;
        _markSin = 0;
        _spaceCos = 0;
        _spaceSin = 0;
        _previousToneMark = true;
        _markInPhase.Reset();
        _markQuadrature.Reset();
        _spaceInPhase.Reset();
        _spaceQuadrature.Reset();
        _timing.Reset();
        _deframer.Reset();
    }

    /// <summary>
    /// Builds a unit-energy Hann-windowed tone kernel: one arm of the matched filter
    /// that turns the sample stream into the loop's per-sample tone measure.
    /// </summary>
    private static float[] ToneKernel(int length, double frequency, int sampleRate, bool quadrature)
    {
        float[] kernel = new float[length];
        double energy = 0.0;
        for (int index = 0; index < length; index++)
        {
            double window = 0.5 - (0.5 * Math.Cos(TwoPi * index / (length - 1)));
            double phase = TwoPi * frequency * index / sampleRate;
            double value = window * (quadrature ? Math.Sin(phase) : Math.Cos(phase));
            kernel[index] = (float)value;
            energy += value * value;
        }

        float scale = (float)(1.0 / Math.Sqrt(energy));
        for (int index = 0; index < length; index++)
        {
            kernel[index] *= scale;
        }

        return kernel;
    }

    private void ProcessSample(float sample, List<byte[]> frames)
    {
        float markInPhase = _markInPhase.Process(sample);
        float markQuadrature = _markQuadrature.Process(sample);
        float spaceInPhase = _spaceInPhase.Process(sample);
        float spaceQuadrature = _spaceQuadrature.Process(sample);

        double markPower = (markInPhase * markInPhase) + (markQuadrature * markQuadrature);
        double spacePower = (spaceInPhase * spaceInPhase) + (spaceQuadrature * spaceQuadrature);
        float softValue = (float)((markPower - spacePower) / (markPower + spacePower + SoftValueFloor));

        if (_timing.Process(softValue))
        {
            if (_sampleInBit > 0)
            {
                FinalizeBit(frames);
            }

            _sampleInBit = 0;
        }

        double markAngle = TwoPi * _markFrequency * _sampleInBit / _sampleRate;
        double spaceAngle = TwoPi * _spaceFrequency * _sampleInBit / _sampleRate;

        _markCos += sample * Math.Cos(markAngle);
        _markSin += sample * Math.Sin(markAngle);
        _spaceCos += sample * Math.Cos(spaceAngle);
        _spaceSin += sample * Math.Sin(spaceAngle);

        _sampleInBit++;
    }

    private void FinalizeBit(List<byte[]> frames)
    {
        double markMagnitudeSquared = (_markCos * _markCos) + (_markSin * _markSin);
        double spaceMagnitudeSquared = (_spaceCos * _spaceCos) + (_spaceSin * _spaceSin);
        bool toneIsMark = markMagnitudeSquared >= spaceMagnitudeSquared;

        // NRZI: a tone change is a 0 bit, a held tone is a 1 bit.
        byte dataBit = toneIsMark == _previousToneMark ? (byte)1 : (byte)0;
        byte[]? frame = _deframer.Feed(dataBit);
        if (frame is not null)
        {
            frames.Add(frame);
        }

        _previousToneMark = toneIsMark;

        _markCos = 0;
        _markSin = 0;
        _spaceCos = 0;
        _spaceSin = 0;
    }
}
