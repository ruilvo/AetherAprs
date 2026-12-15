// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems.Afsk;
using AetherAprs.Modems.Fx25;

namespace AetherAprs.Modems.G3ruh;

/// <summary>
/// G3RUH baseband demodulator (ADR-0018): recovers the bit stream from the shaped baseband
/// the radio's FM stage produced, then NRZI-decodes and descrambles it into HDLC frames.
/// </summary>
/// <remarks>
/// <para>
/// The radio's FM discriminator is what turns the received frequency excursion back into a
/// baseband level; the audio this class receives is that level. So the software front end is
/// a matched filter over one symbol, the shared <see cref="SymbolTimingLoop"/> driving the bit
/// clock off the level transitions, a slicer reading the eye at each symbol's centre, NRZI
/// decode, the G3RUH descrambler, and the same <see cref="HdlcDeframer"/> AFSK uses. Framing
/// does not know which modem produced the bits.
/// </para>
/// <para>
/// NRZI decoding comes before descrambling because the transmitter scrambled before NRZI
/// (ADR-0018). The descrambler must see the same bit stream the scrambler emitted, which is the
/// stream after NRZI removal on receive.
/// </para>
/// <para>
/// The bit boundary the timing loop reports is where the level is about to change; the eye is
/// half a symbol later, where the level has settled. A short delay line of the filtered samples
/// lets the slicer read the sample from the eye centre of the symbol the boundary opened, so the
/// decision does not depend on a magic offset re-derived for every rate.
/// </para>
/// <para>
/// The slicer's normalised distance from its threshold is accumulated over the last symbols and
/// exposed as <see cref="SymbolConfidence"/>: near one for a clean symbol, near zero for noise.
/// It is the number the port detail page and the diagnostics export show, and it is how a
/// failed 9600 attempt is told apart from a silent one (ADR-0019).
/// </para>
/// </remarks>
public sealed class BasebandFskDemodulator
{
    private readonly MatchedFilter _filter;
    private readonly SymbolTimingLoop _timing;
    private readonly Slicer _slicer = new();
    private readonly HdlcDeframer _deframer = new();
    private readonly G3RuhDescrambler _descrambler = new();

    private readonly float[] _confidenceRecent;

    /// <summary>How many recent decisions the confidence average spans.</summary>
    private const int ConfidenceWindow = 32;

    /// <summary>
    /// The delay, in samples, between a bit boundary and the sample at that symbol's eye
    /// centre. The eye of a bit is half a symbol past the boundary the timing loop reports,
    /// because the boundary is where the level is about to change and the eye is where it has
    /// settled.
    /// </summary>
    private readonly int _eyeDelaySamples;

    /// <summary>
    /// A ring of the filtered samples, long enough to hold the eye delay, so the slicer can read
    /// the sample from the eye centre once the timing loop says the boundary came.
    /// </summary>
    private readonly float[] _delayLine;

    private int _delayIndex;
    private int _confidenceIndex;
    private int _confidenceCount;

    // NRZI reference: the modulator starts at +1 and flips on a 0, so the receiver's reference
    // before the first bit is +1 and "level changed" decodes to 0.
    private bool _previousLevelHigh = true;

    private long _framesDecoded;
    private long _framesRejectedByFcs;
    private long _fx25CorrectedBytes;

    private double _symbolConfidence;

    /// <summary>
    /// Initializes a new instance of <see cref="BasebandFskDemodulator"/>.
    /// </summary>
    /// <param name="sampleRate">The input sample rate.</param>
    /// <param name="profile">The mode profile supplying the symbol rate.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="profile"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The profile is AFSK (a tone pair), not the baseband mode this front end decodes.
    /// </exception>
    public BasebandFskDemodulator(SampleRate sampleRate, ModemProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (profile.MarkFrequency.Value != 0.0 || profile.SpaceFrequency.Value != 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile),
                profile,
                "The baseband demodulator decodes a baseband mode, not an AFSK tone pair.");
        }

        _filter = new MatchedFilter(profile, sampleRate);

        double samplesPerBit = (double)sampleRate.Value / profile.Baud.Value;
        // Phase-only tracking: a shaped baseband pulse has spurious zero crossings at its edges,
        // and the loop's period (integral) term chases them until the grid wanders off the
        // symbols. The AFSK modes keep the integral term, which follows a drifting clock;
        // baseband tracks the phase alone.
        _timing = new SymbolTimingLoop(samplesPerBit, _filter.GroupDelaySamples, integralGain: 0.0);

        _eyeDelaySamples = Math.Max(1, (int)Math.Round(samplesPerBit / 2.0));
        _delayLine = new float[_eyeDelaySamples + 1];

        _confidenceRecent = new float[ConfidenceWindow];
    }

    /// <summary>Whether the symbol timing loop has locked onto the incoming signal.</summary>
    public bool Locked => _timing.Locked;

    /// <summary>The last symbol timing error, in bits, in the range ±0.5.</summary>
    public double TimingError => _timing.TimingError;

    /// <summary>
    /// The mean of the slicer's confidence over the last symbols: near one for a clean signal,
    /// near zero for noise or a path too narrow to carry the mode (ADR-0019, T-058).
    /// </summary>
    public double SymbolConfidence => Volatile.Read(ref _symbolConfidence);

    /// <summary>
    /// Frames that verified their FCS and were returned to the caller, since this receiver was
    /// constructed.
    /// </summary>
    public long FramesDecoded => Interlocked.Read(ref _framesDecoded);

    /// <summary>
    /// Frames that completed between two flags but failed their FCS, since this receiver was
    /// constructed: neither their own FCS verified nor an FX.25 correction recovered them.
    /// </summary>
    public long FramesRejectedByFcs => Interlocked.Read(ref _framesRejectedByFcs);

    /// <summary>Bytes FX.25 forward error correction repaired, since this receiver was constructed.</summary>
    public long Fx25CorrectedBytes => Interlocked.Read(ref _fx25CorrectedBytes);

    /// <summary>
    /// Processes a block of PCM samples, returning any AX.25 frames decoded (data payload, FCS
    /// stripped). Trailing partial bits are buffered for the next call.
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
    /// Finalizes the last in-progress bit and returns any frame it completes. Call this once at
    /// the end of a capture so a frame whose trailing flag is the final bit is not dropped.
    /// </summary>
    /// <returns>Any frames completed by the final bit.</returns>
    public IReadOnlyList<byte[]> Flush()
    {
        List<byte[]> frames = [];

        // A live capture carries silence after the last symbol; feeding the same silence lets
        // the delay line carry the last bits to their eye before the capture is closed.
        for (int index = 0; index < _eyeDelaySamples + 1; index++)
        {
            ProcessSample(0f, frames);
        }

        return frames;
    }

    /// <summary>Resets the demodulator, its deframer and descrambler to a clean state.</summary>
    public void Reset()
    {
        _filter.Reset();
        _timing.Reset();
        _slicer.Reset();
        _deframer.Reset();
        _descrambler.Reset();
        Array.Clear(_delayLine);
        Array.Clear(_confidenceRecent);
        _delayIndex = 0;
        _confidenceIndex = 0;
        _confidenceCount = 0;
        _previousLevelHigh = true;
        Volatile.Write(ref _symbolConfidence, 0.0);
    }

    private void ProcessSample(float sample, List<byte[]> frames)
    {
        float filtered = _filter.Process(sample);

        _delayLine[_delayIndex] = filtered;
        _delayIndex = _delayIndex + 1 == _delayLine.Length ? 0 : _delayIndex + 1;

        if (!_timing.Process(filtered))
        {
            return;
        }

        // The boundary closed the previous symbol; its eye centre sits _eyeDelaySamples back in
        // the delay line, where the level had settled.
        FinalizeBit(frames);
    }

    private void FinalizeBit(List<byte[]> frames)
    {
        // The oldest sample in the ring is exactly _eyeDelaySamples before the newest, because
        // the ring holds _eyeDelaySamples + 1 entries and _delayIndex now points at the entry
        // that will be overwritten next.
        float eye = _delayLine[_delayIndex];

        Slicer.Decision decision = _slicer.Slice(eye);
        RecordConfidence((float)decision.Confidence);

        bool levelHigh = decision.High;

        // NRZI: a level change is a 0 bit, a held level is a 1 bit.
        byte dataBit = levelHigh == _previousLevelHigh ? (byte)1 : (byte)0;
        _previousLevelHigh = levelHigh;

        // The descrambler sees the NRZI-decoded stream, which is what the transmitter scrambled
        // before NRZI (ADR-0018).
        dataBit = _descrambler.Descramble(dataBit);

        if (_deframer.TryReadFrame(dataBit, out byte[]? received))
        {
            AcceptFrame(received, frames);
        }
    }

    /// <summary>
    /// Decides what a completed HDLC frame is: a plain AX.25 frame whose own FCS verified, or an
    /// FX.25 block the forward error correction recovered (ADR-0013). Anything else is a
    /// rejection.
    /// </summary>
    private void AcceptFrame(byte[]? received, List<byte[]> frames)
    {
        if (received is null)
        {
            return;
        }

        if (HdlcFramer.IsFcsValid(received))
        {
            Interlocked.Increment(ref _framesDecoded);
            frames.Add(received[..^2]);
            return;
        }

        if (Fx25Decoder.TryUnwrap(received, out ReadOnlySpan<byte> payload, out int correctedBytes))
        {
            Interlocked.Increment(ref _framesDecoded);
            Interlocked.Add(ref _fx25CorrectedBytes, correctedBytes);
            frames.Add(payload.ToArray());
            return;
        }

        Interlocked.Increment(ref _framesRejectedByFcs);
    }

    private void RecordConfidence(float confidence)
    {
        _confidenceRecent[_confidenceIndex] = confidence;
        _confidenceIndex = _confidenceIndex + 1 == ConfidenceWindow ? 0 : _confidenceIndex + 1;
        if (_confidenceCount < ConfidenceWindow)
        {
            _confidenceCount++;
        }

        double sum = 0.0;
        for (int index = 0; index < _confidenceCount; index++)
        {
            sum += _confidenceRecent[index];
        }

        Volatile.Write(ref _symbolConfidence, _confidenceCount == 0 ? 0.0 : sum / _confidenceCount);
    }
}
