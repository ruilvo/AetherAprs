// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;

namespace AetherAprs.Services.Audio;

/// <summary>
/// Owns the exclusive claim on each audio device (ADR-0009). Acquisition and release
/// both happen under one lock: this is a start-up path, not a hot path, and a single
/// owner keeps the occupancy map consistent.
/// </summary>
public sealed class AudioDeviceLeaseRegistry : IAudioDeviceLeaseRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<AudioDeviceId, AudioDeviceLease> _holders = [];

    /// <inheritdoc/>
    public bool TryAcquire(AudioDeviceId device, Guid portId, out IAudioDeviceLease? lease)
    {
        lock (_gate)
        {
            if (_holders.ContainsKey(device))
            {
                lease = null;
                return false;
            }

            AudioDeviceLease granted = new(this, device, portId);
            _holders.Add(device, granted);
            lease = granted;
            return true;
        }
    }

    /// <inheritdoc/>
    public IAudioDeviceLease? FindHolder(AudioDeviceId device)
    {
        lock (_gate)
        {
            return _holders.TryGetValue(device, out AudioDeviceLease? lease) ? lease : null;
        }
    }

    /// <summary>
    /// Releases a claim the registry itself granted. A claim that is no longer the
    /// current holder's is ignored, so a late dispose cannot free another port's claim.
    /// </summary>
    /// <param name="lease">The claim being released.</param>
    internal void Release(AudioDeviceLease lease)
    {
        lock (_gate)
        {
            if (_holders.TryGetValue(lease.Device, out AudioDeviceLease? current)
                && ReferenceEquals(current, lease))
            {
                _holders.Remove(lease.Device);
            }
        }
    }
}
