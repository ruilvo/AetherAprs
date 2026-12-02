// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// AFSK demodulator: converts a PCM float sample stream back into decoded AX.25
/// frames.
///
/// The front end is a band-pass pre-filter followed by a tone correlator
/// (ADR-0003). The filter removes everything outside the two tones' pass band —
/// adjacent stations, squelch tails, the receiver's noise floor — and the
/// correlator turns what is left into a soft value whose sign is the current tone.
/// Consecutive tones are NRZI-decoded (a tone change is a 0, a held tone is a 1)
/// and fed to an <see cref="HdlcDeframer"/> that reassembles HDLC frames and
/// verifies their CRC-16/X.25 FCS.
/// </summary>
/// <remarks>
/// The bit clock is recovered by <see cref="SymbolTimingLoop"/> from the tone
/// transitions rather than from a fixed sample grid, so a transmitter clock that
/// drifts against the capture clock is followed across the frame (ADR-0002). The
/// loop reports a bit boundary; the samples around it are scored as one bit.
///
/// The front end delays the signal it describes: the correlator reports the window
/// ending now, which is centred half a window ago, and the pre-filter adds its own
/// group delay on top. A bit boundary is therefore held for that delay plus half a
/// symbol before its bit is read, so the decision is taken where the eye is widest
/// rather than at the transition.
///
/// The NRZI reference tone before the first bit is mark, matching the
/// modulator's initial state, so the leading flag bit decodes correctly.
/// </remarks>
public sealed class AfskDemodulator
{
    private readonly BandPassFilter _filter;
    private readonly ToneCorrelator _correlator;
    private readonly SymbolTimingLoop _timing;
    private readonly bool[] _boundaryHistory;
    private readonly int _decisionOffsetSamples;

    // Position in the boundary delay line.
    private int _historyIndex;

    // The soft value the correlator produced for the sample being processed now.
    private float _softValue;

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
    /// <exception cref="ArgumentNullException"><paramref name="profile"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The profile is baseband and has no tone pair this front end can decode.
    /// </exception>
    public AfskDemodulator(SampleRate sampleRate, ModemProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        _filter = new BandPassFilter(profile, sampleRate);
        _correlator = new ToneCorrelator(profile, sampleRate);

        double samplesPerBit = (double)sampleRate.Value / profile.Baud.Value;
        _timing = new SymbolTimingLoop(
            samplesPerBit,
            _filter.GroupDelaySamples + _correlator.GroupDelaySamples);

        // The correlator value that belongs to a symbol's eye centre arrives half a
        // symbol after that symbol's boundary, plus however long the pre-filter held
        // the signal. Boundary events are delayed by exactly that much.
        _decisionOffsetSamples = Math.Max(
            0,
            (int)Math.Round((0.5 * samplesPerBit) + _filter.GroupDelaySamples - 0.5));

        _boundaryHistory = new bool[_decisionOffsetSamples + 1];
    }

    /// <summary>Whether the symbol timing loop has locked onto the incoming signal.</summary>
    public bool Locked => _timing.Locked;

    /// <summary>The last symbol timing error, in bits, in the range ±0.5.</summary>
    public double TimingError => _timing.TimingError;

    /// <summary>
    /// How much of the last window's energy the decided tone explained. Near one for a
    /// clean tone, near zero for noise.
    /// </summary>
    public float Confidence { get; private set; }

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

        // The front end holds the last bits in flight: the correlator reports a window
        // that ends now and the pre-filter delays the signal on top of that. A live
        // capture would carry on with the next block, so the capture is finished by
        // feeding the silence that follows it.
        for (int index = 0; index <= _decisionOffsetSamples; index++)
        {
            ProcessSample(0f, frames);
        }

        if (Array.IndexOf(_boundaryHistory, true) >= 0)
        {
            FinalizeBit(frames);
            Array.Clear(_boundaryHistory);
        }

        return frames;
    }

    /// <summary>
    /// Resets the demodulator and its internal deframer to a clean state.
    /// </summary>
    public void Reset()
    {
        _filter.Reset();
        _correlator.Reset();
        _timing.Reset();
        _deframer.Reset();
        Array.Clear(_boundaryHistory);
        _historyIndex = 0;
        _softValue = 0f;
        _previousToneMark = true;
        Confidence = 0f;
    }

    private void ProcessSample(float sample, List<byte[]> frames)
    {
        (float softValue, float confidence) = _correlator.Correlate(_filter.Process(sample));
        _softValue = softValue;
        Confidence = confidence;

        _boundaryHistory[_historyIndex] = _timing.Process(softValue);

        int readIndex = _historyIndex - _decisionOffsetSamples;
        if (readIndex < 0)
        {
            readIndex += _boundaryHistory.Length;
        }

        bool boundaryDue = _boundaryHistory[readIndex];
        _boundaryHistory[readIndex] = false;

        _historyIndex = _historyIndex + 1 == _boundaryHistory.Length ? 0 : _historyIndex + 1;

        if (boundaryDue)
        {
            FinalizeBit(frames);
        }
    }

    private void FinalizeBit(List<byte[]> frames)
    {
        bool toneIsMark = _softValue >= 0f;

        // NRZI: a tone change is a 0 bit, a held tone is a 1 bit.
        byte dataBit = toneIsMark == _previousToneMark ? (byte)1 : (byte)0;
        byte[]? frame = _deframer.Feed(dataBit);
        if (frame is not null)
        {
            frames.Add(frame);
        }

        _previousToneMark = toneIsMark;
    }
}
