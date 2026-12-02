// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Services.Audio;

/// <summary>
/// Decides which port may use an audio device, so two ports can never fight over one
/// capture stream (ADR-0009).
/// </summary>
/// <remarks>
/// The refusal is a domain result rather than an exception: a caller reports which
/// port already holds the device instead of catching a failure.
/// </remarks>
public interface IAudioDeviceLeaseRegistry
{
    /// <summary>
    /// Claims a device for a port.
    /// </summary>
    /// <param name="device">The device to claim.</param>
    /// <param name="portId">The port that wants it.</param>
    /// <param name="lease">The claim when it was granted; otherwise <see langword="null"/>.</param>
    /// <returns>
    /// True when the device was free; false when any port already holds it, including
    /// the caller's own earlier claim.
    /// </returns>
    bool TryAcquire(AudioDeviceId device, Guid portId, out IAudioDeviceLease? lease);

    /// <summary>
    /// Reports which port holds a device.
    /// </summary>
    /// <param name="device">The device to look up.</param>
    /// <returns>The holder's claim, or <see langword="null"/> when the device is free.</returns>
    IAudioDeviceLease? FindHolder(AudioDeviceId device);
}
