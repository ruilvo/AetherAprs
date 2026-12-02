// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Models.Quantities;

/// <summary>
/// A sample rate in samples per second: a positive whole number. The unit is
/// part of the type, so a sample rate cannot be passed where a baud rate is
/// expected.
/// </summary>
public readonly record struct SampleRate
{
    /// <summary>
    /// The CD-audio sample rate in hertz, the one home for the value the audio
    /// services produce.
    /// </summary>
    public const int CdAudioHertz = 44100;

    /// <summary>The CD-audio sample rate used by the audio capture and playback services.</summary>
    public static readonly SampleRate CdAudio = new(CdAudioHertz);

    private SampleRate(int value) => Value = value;

    /// <summary>Gets the sample rate in samples per second.</summary>
    public int Value { get; }

    /// <summary>
    /// Tries to name a sample rate.
    /// </summary>
    /// <param name="value">The sample rate in samples per second; positive.</param>
    /// <param name="sampleRate">The sample rate when the value is valid.</param>
    /// <returns>True when the value names a sample rate.</returns>
    public static bool TryCreate(int value, out SampleRate sampleRate)
    {
        sampleRate = default;
        if (value <= 0)
        {
            return false;
        }

        sampleRate = new SampleRate(value);
        return true;
    }

    /// <summary>
    /// Names the sample rate a platform device reports, rejecting a rate that
    /// cannot describe samples. This is the only entry point for a rate that
    /// arrives as a bare integer from the platform.
    /// </summary>
    /// <param name="value">The sample rate in samples per second; positive.</param>
    /// <returns>The reported sample rate.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="value"/> is not positive.
    /// </exception>
    public static SampleRate FromDevice(int value) => TryCreate(value, out SampleRate sampleRate)
        ? sampleRate
        : throw new ArgumentOutOfRangeException(
            nameof(value), value, "A sample rate must be positive.");
}
