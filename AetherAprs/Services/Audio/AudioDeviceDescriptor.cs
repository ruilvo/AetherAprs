// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Services.Audio;

/// <summary>
/// One audio device the platform offers, described by what it reports rather
/// than by what it might support (ADR-0010).
/// </summary>
public sealed record AudioDeviceDescriptor
{
    /// <summary>
    /// Initializes a new instance of <see cref="AudioDeviceDescriptor"/>.
    /// </summary>
    /// <param name="id">The platform identity of the device.</param>
    /// <param name="label">The human-readable name the platform reports.</param>
    /// <param name="direction">Whether the device captures or plays samples.</param>
    /// <param name="nativeSampleRate">
    /// The rate the device reports as its own; a selection may ask for another
    /// rate and the platform negotiates it.
    /// </param>
    /// <param name="channelCount">The number of channels the device reports.</param>
    /// <param name="isDefault">Whether the platform currently routes to this device.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="label"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="channelCount"/> is not positive.
    /// </exception>
    public AudioDeviceDescriptor(
        AudioDeviceId id,
        string label,
        AudioDeviceDirection direction,
        SampleRate nativeSampleRate,
        int channelCount,
        bool isDefault)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channelCount);

        Id = id;
        Label = label;
        Direction = direction;
        NativeSampleRate = nativeSampleRate;
        ChannelCount = channelCount;
        IsDefault = isDefault;
    }

    /// <summary>Gets the platform identity of the device.</summary>
    public AudioDeviceId Id { get; }

    /// <summary>Gets the human-readable name the platform reports.</summary>
    public string Label { get; }

    /// <summary>Gets a value indicating whether the device captures or plays samples.</summary>
    public AudioDeviceDirection Direction { get; }

    /// <summary>Gets the sample rate the device reports as its own.</summary>
    public SampleRate NativeSampleRate { get; }

    /// <summary>Gets the number of channels the device reports.</summary>
    public int ChannelCount { get; }

    /// <summary>Gets a value indicating whether the platform currently routes to this device.</summary>
    public bool IsDefault { get; }
}
