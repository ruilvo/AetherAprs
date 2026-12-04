// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// Recovers the tone decision from a filtered AFSK signal, one sample at a time, so the
/// symbol timing loop and the carrier offset estimator can drive either detector
/// (ADR-0015).
/// </summary>
/// <remarks>
/// The interface exists because two real detectors implement it and the profile chooses
/// between them: a per-bit tone correlator for Bell 202 (ADR-0003) and a frequency
/// discriminator for HF 300 (ADR-0015). Both report a soft value whose sign is the
/// current tone and whose magnitude is the decision margin, and both report a phase the
/// offset estimator reads across symbols.
/// </remarks>
internal interface IToneDetector
{
    /// <summary>The integration window, in samples.</summary>
    int WindowSamples { get; }

    /// <summary>
    /// The delay between a sample arriving and the instant its soft value describes, in
    /// samples. The timing loop subtracts it so a delayed transition is not read as a
    /// timing error.
    /// </summary>
    double GroupDelaySamples { get; }

    /// <summary>
    /// How long after a bit boundary the soft value for that bit is read, in samples. It
    /// carries the half-symbol eye centre and the detector's own compensation, so the
    /// demodulator only adds the pre-filter's group delay to it.
    /// </summary>
    double EyeCentreSamples { get; }

    /// <summary>
    /// The phase of the mark component at the last sample, in radians. The discriminator
    /// reports one analytic phase, so both tone properties carry the same value there.
    /// </summary>
    double MarkPhase { get; }

    /// <summary>The phase of the space component at the last sample, in radians.</summary>
    double SpacePhase { get; }

    /// <summary>
    /// Moves the detector's reference frequencies by the same amount, which is what a
    /// receiver offset does to a tone pair (ADR-0004).
    /// </summary>
    /// <param name="offset">The shift to apply, relative to the profile's tone pair.</param>
    void ShiftBy(FrequencyOffset offset);

    /// <summary>
    /// Consumes one filtered sample and reports the tone measure it produced.
    /// </summary>
    /// <param name="sample">The next (already filtered) sample.</param>
    /// <returns>
    /// The soft value — positive for mark, magnitude the decision margin — and the
    /// confidence that the decided tone explains the window: near one for a tone, near
    /// zero for noise.
    /// </returns>
    (float SoftValue, float Confidence) Detect(float sample);

    /// <summary>Returns the detector to the state a freshly built instance is in.</summary>
    void Reset();
}
