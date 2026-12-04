// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems;

/// <summary>
/// One snapshot of what a modem's receiver has done since it started. This is the
/// single place a user or a maintainer looks when something does not decode, so the
/// port detail page and the diagnostics export both render this record and never
/// recompute a number from live state.
/// </summary>
/// <remarks>
/// The modem that owns the receiver is the only writer. Every consumer receives the
/// snapshot through <see cref="Aprs.IAprsModem.Statistics"/>; nothing else counts
/// frames, and nothing else holds a second copy that could disagree.
/// </remarks>
public sealed record ModemStatistics
{
    public ModemStatistics(
        long framesDecoded,
        long framesRejectedByFcs,
        FrequencyOffset estimatedCarrierOffset,
        double timingError,
        long droppedSampleBlocks,
        SampleRate negotiatedSampleRate,
        int channelCount,
        long fx25CorrectedBytes,
        bool tuningLocked,
        double symbolConfidence = 0.0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(framesDecoded);
        ArgumentOutOfRangeException.ThrowIfNegative(framesRejectedByFcs);
        ArgumentOutOfRangeException.ThrowIfNegative(droppedSampleBlocks);
        ArgumentOutOfRangeException.ThrowIfNegative(fx25CorrectedBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(channelCount);

        if (!double.IsFinite(timingError))
        {
            throw new ArgumentOutOfRangeException(
                nameof(timingError),
                timingError,
                "The symbol timing error must be a finite number of bit periods.");
        }

        if (!double.IsFinite(symbolConfidence) || symbolConfidence is < 0.0 or > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(symbolConfidence),
                symbolConfidence,
                "The symbol confidence is a normalised value in [0, 1].");
        }

        FramesDecoded = framesDecoded;
        FramesRejectedByFcs = framesRejectedByFcs;
        EstimatedCarrierOffset = estimatedCarrierOffset;
        TimingError = timingError;
        DroppedSampleBlocks = droppedSampleBlocks;
        NegotiatedSampleRate = negotiatedSampleRate;
        ChannelCount = channelCount;
        Fx25CorrectedBytes = fx25CorrectedBytes;
        TuningLocked = tuningLocked;
        SymbolConfidence = symbolConfidence;
    }

    /// <summary>Frames whose FCS verified and which were handed to the packet parser.</summary>
    public long FramesDecoded { get; }

    /// <summary>
    /// Frames that completed between two flags but failed their FCS. A rejected frame
    /// is never silent: it is counted here so a receiver that only hears noise is
    /// distinguishable from one that is not running.
    /// </summary>
    public long FramesRejectedByFcs { get; }

    /// <summary>
    /// The measured offset of the received signal from the profile's tone pair
    /// (ADR-0004). It is signed, and it never includes the operator's tuning shift.
    /// </summary>
    public FrequencyOffset EstimatedCarrierOffset { get; }

    /// <summary>The symbol timing error in bit periods, in the range ±0.5.</summary>
    public double TimingError { get; }

    /// <summary>
    /// Captured blocks discarded before the receiver saw them. Zero while capture and
    /// decoding share one thread; the per-port DSP worker becomes the owner in M2
    /// (ADR-0011).
    /// </summary>
    public long DroppedSampleBlocks { get; }

    /// <summary>The rate the capture device actually reported.</summary>
    public SampleRate NegotiatedSampleRate { get; }

    /// <summary>The number of channels the capture produced.</summary>
    public int ChannelCount { get; }

    /// <summary>
    /// Bytes FX.25 forward error correction repaired. Zero when every decoded frame was
    /// heard cleanly; a growing value means the link is marginal but still decodable
    /// (ADR-0013).
    /// </summary>
    public long Fx25CorrectedBytes { get; }

    /// <summary>
    /// Whether the carrier offset estimate is confirmed and inside the profile's bound,
    /// which is what the tuning indicator renders (ADR-0016).
    /// </summary>
    public bool TuningLocked { get; }

    /// <summary>
    /// The mean of the slicer's confidence over the recent symbols, in [0, 1]: near one for a
    /// clean signal, near zero for noise or an audio path too narrow to carry the mode. It is
    /// the number that tells an operator "the path is not wide enough" rather than leaving a
    /// failed attempt indistinguishable from silence (ADR-0019).
    /// </summary>
    public double SymbolConfidence { get; }
}
