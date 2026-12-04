// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;

namespace AetherAprs.Services.Audio;

/// <summary>
/// The one hard gate the app applies to a mode: whether the device reports a sample rate at or
/// above the mode's floor (ADR-0017, ADR-0019).
/// </summary>
/// <remarks>
/// <para>
/// The floor is a checkable device fact, so it is enforced. Everything else about whether the
/// analogue path can carry a signal — a phone speaker, a network audio codec — is unknowable and
/// left to the operator and the statistics (ADR-0019), which is why this type deliberately
/// answers only the sample-rate question and never probes the channel.
/// </para>
/// <para>
/// The result is a domain type rather than a <c>bool</c> or an exception: a refusal names both
/// rates so the settings page can explain what to change, and a caller cannot silently ignore the
/// reason. A boolean would lose the numbers and an exception would be a control-flow accident for
/// a configuration the operator is expected to fix.
/// </para>
/// </remarks>
public static class MinimumSampleRateGate
{
    /// <summary>
    /// Evaluates whether <paramref name="reported"/> meets <paramref name="profile"/>'s floor.
    /// </summary>
    /// <param name="profile">The mode profile whose floor applies.</param>
    /// <param name="reported">The rate the device advertises or negotiated.</param>
    /// <returns><see cref="Result.Allowed"/> at or above the floor, otherwise <see cref="Result.TooLow"/>.</returns>
    /// <exception cref="System.ArgumentNullException">Thrown when <paramref name="profile"/> is null.</exception>
    public static Result Evaluate(ModemProfile profile, SampleRate reported)
    {
        System.ArgumentNullException.ThrowIfNull(profile);

        // "Minimum" is inclusive: a device that reports exactly the floor carries the mode.
        return reported.Value >= profile.MinimumSampleRate.Value
            ? new Result.Allowed()
            : new Result.TooLow(profile.MinimumSampleRate, reported);
    }

    /// <summary>The outcome of evaluating a device's rate against a mode's floor.</summary>
    public abstract record Result
    {
        private Result()
        {
        }

        /// <summary>The device meets the mode's floor.</summary>
        public sealed record Allowed : Result;

        /// <summary>
        /// The device reports a rate below the mode's floor. Both rates are carried so the
        /// operator is told what is required and what was reported.
        /// </summary>
        /// <param name="Required">The mode's minimum sample rate.</param>
        /// <param name="Reported">The rate the device reported.</param>
        public sealed record TooLow(SampleRate Required, SampleRate Reported) : Result;
    }
}
