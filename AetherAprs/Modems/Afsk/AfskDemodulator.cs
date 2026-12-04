// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems.Fx25;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// AFSK demodulator: converts a PCM float sample stream back into decoded AX.25
/// frames.
///
/// The front end is a band-pass pre-filter followed by the tone detector the profile
/// selects: a per-bit tone correlator for Bell 202 (ADR-0003) or a phase-difference
/// frequency discriminator for HF 300 (ADR-0015). The filter removes everything outside
/// the two tones' pass band — adjacent stations, squelch tails, the receiver's noise
/// floor — and the detector turns what is left into a soft value whose sign is the
/// current tone. Consecutive tones are NRZI-decoded (a tone change is a 0, a held tone
/// is a 1) and fed to an <see cref="HdlcDeframer"/> that reassembles HDLC frames and
/// verifies their CRC-16/X.25 FCS.
/// </summary>
/// <remarks>
/// The bit clock is recovered by <see cref="SymbolTimingLoop"/> from the tone
/// transitions rather than from a fixed sample grid, so a transmitter clock that
/// drifts against the capture clock is followed across the frame (ADR-0002). The
/// loop reports a bit boundary; the samples around it are scored as one bit.
///
/// The front end delays the signal it describes: the detector reports the window
/// ending now, which is centred half a window ago, and the pre-filter adds its own
/// group delay on top. A bit boundary is therefore held for that delay plus the
/// detector's eye-centre offset before its bit is read, so the decision is taken
/// where the eye is widest rather than at the transition.
///
/// The NRZI reference tone before the first bit is mark, matching the
/// modulator's initial state, so the leading flag bit decodes correctly.
/// </remarks>
public sealed class AfskDemodulator
{
    private readonly BandPassFilter _filter;
    private readonly IToneDetector _detector;
    private readonly CarrierOffsetEstimator _offset;
    private readonly SymbolTimingLoop _timing;
    private readonly bool[] _boundaryHistory;
    private readonly int _decisionOffsetSamples;

    /// <summary>The smallest decision margin that still counts as a tone worth measuring.</summary>
    private const float OffsetMargin = 0.6f;

    /// <summary>
    /// The smallest coherence that still counts as one tone. A window that caught the edge
    /// of a tone change holds two, and its phase is the phase of neither.
    /// </summary>
    private const float OffsetConfidence = 0.5f;

    /// <summary>
    /// How far the symbol clock may be from the eye centre, in bits, for the sample a
    /// decision is taken at to be the sample its window is centred on. Half a bit is the
    /// widest a decision that still names a tone can be; a quarter admits the longer coast an
    /// HF signal spends between transitions without letting a decision on the far side of the
    /// eye into the estimate.
    /// </summary>
    private const double OffsetTimingTolerance = 0.25;

    /// <summary>
    /// How far the estimate must move before the correlator's references are shifted again.
    /// A rebuild is transparent, but there is no value in doing one per symbol.
    /// </summary>
    private const double ShiftThresholdHertz = 2.0;

    // Which sample of the stream is being processed, so the offset estimator can measure
    // the rotation between two decisions taken a whole number of samples apart.
    private long _sampleIndex;

    // The shift the correlator's references are currently moved by.
    private FrequencyOffset _appliedOffset = FrequencyOffset.Zero;

    // Position in the boundary delay line.
    private int _historyIndex;

    // The soft value the correlator produced for the sample being processed now.
    private float _softValue;

    // NRZI decode state. The modulator starts on the mark tone and toggles on
    // a 0 bit, so the receiver's reference before the first bit is mark and
    // "tone changed" decodes to 0.
    private bool _previousToneMark = true;

    private readonly HdlcDeframer _deframer = new();
    private long _framesDecoded;
    private long _framesRejectedByFcs;
    private long _fx25CorrectedBytes;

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
        _detector = SelectDetector(profile, sampleRate);
        _offset = new CarrierOffsetEstimator(profile, sampleRate);

        double samplesPerBit = (double)sampleRate.Value / profile.Baud.Value;
        _timing = new SymbolTimingLoop(
            samplesPerBit,
            _filter.GroupDelaySamples + _detector.GroupDelaySamples);

        // The detector value that belongs to a symbol's eye centre arrives after that
        // symbol's boundary by the detector's own eye-centre offset, plus however long the
        // pre-filter held the signal. Boundary events are delayed by exactly that much.
        _decisionOffsetSamples = Math.Max(
            0,
            (int)Math.Round(_detector.EyeCentreSamples + _filter.GroupDelaySamples - 0.5));

        _boundaryHistory = new bool[_decisionOffsetSamples + 1];
    }

    /// <summary>
    /// Builds the detector the profile names. The choice is a closed set, so a new
    /// <see cref="DetectorKind"/> fails here rather than being silently routed to a
    /// detector nobody chose.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The profile names a detector this demodulator does not implement.
    /// </exception>
    private static IToneDetector SelectDetector(ModemProfile profile, SampleRate sampleRate) =>
        profile.Detector switch
        {
            DetectorKind.Correlator => new ToneCorrelator(profile, sampleRate),
            DetectorKind.Discriminator => new DiscriminatorDetector(profile, sampleRate),
            _ => throw new ArgumentOutOfRangeException(
                nameof(profile),
                profile.Detector,
                "No tone detector is implemented for this detector kind."),
        };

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
    /// The carrier offset the receiver has measured, relative to the profile's tone pair
    /// (ADR-0004). It is a measurement, not the port's tuning shift: the two are kept apart
    /// so the operator can be told the station is off frequency without being told their
    /// own setting is wrong.
    /// </summary>
    public FrequencyOffset EstimatedOffset => _offset.Estimate;

    /// <summary>
    /// The widest offset the current profile can report. Beyond it the tones overlap each
    /// other's pass band and the estimate would be a guess.
    /// </summary>
    public Hertz OffsetBound => _offset.Bound;

    /// <summary>
    /// Whether the offset estimate has been confirmed and lies inside
    /// <see cref="OffsetBound"/>, which is what the tuning indicator renders (ADR-0016).
    /// </summary>
    public bool OffsetLocked => _offset.Locked;

    /// <summary>
    /// Frames that verified their FCS and were returned to the caller, since this
    /// receiver was constructed.
    /// </summary>
    public long FramesDecoded => Interlocked.Read(ref _framesDecoded);

    /// <summary>
    /// Frames that completed between two flags but were rejected, since this receiver was
    /// constructed: neither their own FCS verified nor an FX.25 correction recovered them.
    /// The count only grows: <see cref="Reset"/> restarts the decoder, it does not erase
    /// what the receiver has already heard.
    /// </summary>
    public long FramesRejectedByFcs => Interlocked.Read(ref _framesRejectedByFcs);

    /// <summary>
    /// Bytes FX.25 forward error correction repaired, since this receiver was constructed.
    /// Zero means every decoded frame was heard cleanly.
    /// </summary>
    public long Fx25CorrectedBytes => Interlocked.Read(ref _fx25CorrectedBytes);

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
        _detector.Reset();
        _offset.Reset();
        _timing.Reset();
        _deframer.Reset();
        Array.Clear(_boundaryHistory);
        _historyIndex = 0;
        _sampleIndex = 0;
        _appliedOffset = FrequencyOffset.Zero;
        _softValue = 0f;
        _previousToneMark = true;
        Confidence = 0f;
    }

    private void ProcessSample(float sample, List<byte[]> frames)
    {
        _sampleIndex++;

        (float softValue, float confidence) = _detector.Detect(_filter.Process(sample));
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

        TrackCarrierOffset(toneIsMark);

        // NRZI: a tone change is a 0 bit, a held tone is a 1 bit.
        byte dataBit = toneIsMark == _previousToneMark ? (byte)1 : (byte)0;
        if (_deframer.TryReadFrame(dataBit, out byte[]? received))
        {
            AcceptFrame(received, frames);
        }

        _previousToneMark = toneIsMark;
    }

    /// <summary>
    /// Decides what a completed HDLC frame is: a plain AX.25 frame whose own FCS verified,
    /// or an FX.25 block whose payload the forward error correction recovered and whose FCS
    /// then verified. Anything else is a rejection (ADR-0013).
    /// </summary>
    /// <remarks>
    /// The plain path is tried first and pays one FCS computation. Only a frame whose FCS
    /// failed is offered to the FX.25 decoder, so a valid plain frame never pays for
    /// Reed–Solomon arithmetic and a plain frame that happens to start with tag-like bytes
    /// is never reinterpreted: its FCS already succeeded.
    /// </remarks>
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

    /// <summary>
    /// Feeds the decided symbol to the offset estimator and moves the correlator's
    /// references when the estimate has settled somewhere new (ADR-0004). Symbols with no
    /// decision margin — silence, or a window that straddles a transition — are not
    /// measured, because their phase is not the phase of a tone.
    /// </summary>
    private void TrackCarrierOffset(bool toneIsMark)
    {
        bool usable = Math.Abs(_softValue) >= OffsetMargin
            && Confidence >= OffsetConfidence
            && Math.Abs(_timing.TimingError) <= OffsetTimingTolerance;

        _offset.Observe(
            _detector.MarkPhase,
            _detector.SpacePhase,
            toneIsMark,
            _sampleIndex,
            _appliedOffset,
            usable);

        FrequencyOffset estimate = _offset.Estimate;
        if (Math.Abs(estimate.Value - _appliedOffset.Value) >= ShiftThresholdHertz)
        {
            _detector.ShiftBy(estimate);
            _appliedOffset = estimate;
        }
    }
}
