// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;

namespace AetherAprs.Services.Audio;

/// <summary>
/// The claim one port holds on one device. Created and released by
/// <see cref="AudioDeviceLeaseRegistry"/>, which stays the only writer of the
/// occupancy map.
/// </summary>
internal sealed class AudioDeviceLease : IAudioDeviceLease
{
    private readonly AudioDeviceLeaseRegistry _registry;
    private int _released;

    internal AudioDeviceLease(AudioDeviceLeaseRegistry registry, AudioDeviceId device, Guid portId)
    {
        _registry = registry;
        Device = device;
        PortId = portId;
    }

    /// <inheritdoc/>
    public AudioDeviceId Device { get; }

    /// <inheritdoc/>
    public Guid PortId { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// Only the first dispose releases. A lease disposed late, after the device was
    /// granted to another port, must not release that port's claim.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
        {
            return;
        }

        _registry.Release(this);
    }
}
