// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Services.Audio;

/// <summary>
/// The platform's identity for one audio device. The unit is part of the type so
/// a device identity cannot be passed where a port identity is expected
/// (ADR-0010).
/// </summary>
/// <remarks>
/// The platform reports the value as a bare number on Android and as a name on
/// other systems, so the core carries it as the invariant text form and only the
/// platform adapter interprets it.
/// </remarks>
public readonly record struct AudioDeviceId
{
    private readonly string _value;

    private AudioDeviceId(string value) => _value = value;

    /// <summary>
    /// The identity of whatever device the platform currently routes to. A host that
    /// enumerates no devices still has a default route, and a session reports this
    /// rather than leaving the bound device unknown.
    /// </summary>
    public static AudioDeviceId PlatformDefault { get; } = new("platform-default");

    /// <summary>Gets the platform identity this value wraps.</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>
    /// Tries to name an audio device from the identity the platform reports.
    /// </summary>
    /// <param name="value">The platform identity; non-empty.</param>
    /// <param name="id">The device identity when the value is valid.</param>
    /// <returns>True when the value names a device.</returns>
    public static bool TryCreate(string? value, out AudioDeviceId id)
    {
        id = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        id = new AudioDeviceId(value);
        return true;
    }

    /// <summary>
    /// Names an audio device from the identity the platform reports.
    /// </summary>
    /// <param name="value">The platform identity; non-empty.</param>
    /// <returns>The device identity.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown if <paramref name="value"/> is null, empty or whitespace.
    /// </exception>
    public static AudioDeviceId FromPlatform(string value) => TryCreate(value, out AudioDeviceId id)
        ? id
        : throw new ArgumentException("An audio device identity cannot be empty.", nameof(value));

    /// <inheritdoc/>
    public override string ToString() => Value;
}
