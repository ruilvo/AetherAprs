// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Modems.G3ruh;

/// <summary>
/// The baseband slicer (ADR-0018): turns the discriminator's continuous level into bits at the
/// symbol instants, with an adaptive reference and a hysteresis band so noise near the
/// threshold does not chatter.
/// </summary>
/// <remarks>
/// <para>
/// The slicer is a separate type because its threshold and hysteresis are the most
/// performance-sensitive parameters in the mode and must be tunable and testable without
/// touching the demodulator's plumbing (ADR-0018).
/// </para>
/// <para>
/// The decision threshold is the slow average of the received level — the "adaptive
/// reference" — rather than a fixed zero, so a DC offset or an amplitude step moves the
/// threshold with the signal instead of dumping a burst of errors. A hysteresis band around
/// the threshold means a symbol must cross clearly to flip the decision: a sample that drifts
/// to the other side of the reference by less than the band does not change the bit. That is
/// what stops noise riding on the level from producing a scatter of spurious bits.
/// </para>
/// <para>
/// The confidence a decision reports is the eye magnitude relative to a slowly-decaying peak
/// hold: near one while the symbol fills the peak the channel can deliver, low when the eye is
/// smeared by a path too narrow to carry the mode. That is the number the operator reads to
/// tell "the audio path is not wide enough" from "a strong signal" (ADR-0019).
/// </para>
/// </remarks>
public sealed class Slicer
{
    /// <summary>
    /// How much of the reference moves toward each new sample. Small enough that one symbol
    /// cannot drag the threshold, large enough to follow a DC offset across a burst.
    /// </summary>
    private const double ReferenceGain = 0.002;

    /// <summary>
    /// The hysteresis band as a fraction of the tracked level swing. A sample must cross the
    /// threshold by this much to flip the decided level.
    /// </summary>
    private const double HysteresisFraction = 0.05;

    /// <summary>
    /// How fast the peak hold decays per symbol. Slow enough to ride out a fade between symbols
    /// but fast enough that a dropped level lowers the reference within a few dozen symbols.
    /// </summary>
    private const double PeakDecay = 0.995;

    /// <summary>The floor the peak hold starts from, so the first symbols are not overconfident.</summary>
    private const double InitialPeak = 0.1;

    private double _reference;
    private double _peak = InitialPeak;
    private bool _high = true;

    /// <summary>
    /// Slices one sample of the discriminator's level into a decision.
    /// </summary>
    /// <param name="level">The filtered baseband level for the symbol.</param>
    /// <returns>The decided bit, whether it changed, and the normalised confidence.</returns>
    public Decision Slice(double level)
    {
        double deviation = level - _reference;
        double band = HysteresisFraction * _peak;

        if (_high && deviation < -band)
        {
            _high = false;
        }
        else if (!_high && deviation > band)
        {
            _high = true;
        }

        // The confidence is the eye magnitude against the slow peak the channel has delivered:
        // a symbol that fills the peak reads as certain, one smeared by a narrow path reads low.
        double magnitude = Math.Abs(deviation);
        double confidence = Math.Clamp(magnitude / _peak, 0.0, 1.0);

        // The reference follows the received level so a DC offset or an amplitude step does
        // not leave the threshold behind; the peak holds the largest eye and decays slowly.
        _reference += ReferenceGain * deviation;
        _peak = Math.Max(magnitude, _peak * PeakDecay);

        return new Decision(_high, confidence);
    }

    /// <summary>Returns the slicer to the state a freshly built instance is in.</summary>
    public void Reset()
    {
        _reference = 0.0;
        _peak = InitialPeak;
        _high = true;
    }

    /// <summary>One slicing decision: the level it decided, and how confident it was.</summary>
    /// <param name="High">Whether the decided symbol was the high level.</param>
    /// <param name="Confidence">The decision confidence in [0, 1].</param>
    public readonly record struct Decision(bool High, double Confidence);
}
