// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Services.Audio;

/// <summary>
/// What a port asks an audio session factory for: either the platform's current
/// default device or one device named by identity, at a preferred sample rate
/// (ADR-0008).
/// </summary>
/// <remarks>
/// The rate is a preference, not a demand: the platform negotiates it, and the
/// session reports the rate it actually bound, so a difference is visible rather
/// than silently assumed away.
/// </remarks>
public sealed record AudioDeviceSelection
{
    /// <summary>
    /// The platform's own default device at the CD-audio rate, which is what a port
    /// selected before devices were selectable used to get.
    /// </summary>
    public static AudioDeviceSelection Default { get; } = new(device: null, SampleRate.CdAudio);

    /// <summary>
    /// Initializes a new instance of <see cref="AudioDeviceSelection"/>.
    /// </summary>
    /// <param name="device">
    /// The device to bind, or <see langword="null"/> to let the platform choose its
    /// default device.
    /// </param>
    /// <param name="preferredSampleRate">The rate the port would like to run at.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="preferredSampleRate"/> is not a positive rate.
    /// </exception>
    public AudioDeviceSelection(AudioDeviceId? device, SampleRate preferredSampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            preferredSampleRate.Value, nameof(preferredSampleRate));

        Device = device;
        PreferredSampleRate = preferredSampleRate;
    }

    /// <summary>
    /// Gets the device to bind, or <see langword="null"/> when the platform's default
    /// device is acceptable.
    /// </summary>
    public AudioDeviceId? Device { get; }

    /// <summary>Gets the rate the port would like to run at.</summary>
    public SampleRate PreferredSampleRate { get; }

    /// <summary>Gets a value indicating whether the platform chooses the device.</summary>
    public bool UsesPlatformDefault => Device is null;
}
