// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Services.Audio;

/// <summary>
/// Raised when a port asks for an audio device the platform cannot bind.
/// </summary>
/// <remarks>
/// Opening a device is an operation whose failure the caller must see, so it fails
/// by exception rather than by a boolean a caller could ignore. The device identity
/// travels with the failure so the operator can be told which device is missing.
/// </remarks>
public sealed class AudioDeviceUnavailableException : InvalidOperationException
{
    /// <summary>Initializes a new instance of <see cref="AudioDeviceUnavailableException"/>.</summary>
    /// <param name="message">Diagnostic message naming the device or the reason.</param>
    /// <param name="device">The device that could not be bound, when one was named.</param>
    public AudioDeviceUnavailableException(string message, AudioDeviceId? device)
        : base(message)
    {
        Device = device;
    }

    /// <summary>Gets the device that could not be bound, when one was named.</summary>
    public AudioDeviceId? Device { get; }
}
