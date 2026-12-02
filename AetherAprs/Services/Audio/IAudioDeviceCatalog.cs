// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;

namespace AetherAprs.Services.Audio;

/// <summary>
/// Answers which audio devices the platform offers, so a port can name the one
/// it uses instead of sharing the process-wide default (ADR-0010).
/// </summary>
/// <remarks>
/// This is a catalog, not a probe: it reports the devices the platform has
/// enumerated and never measures what they can carry.
/// </remarks>
public interface IAudioDeviceCatalog
{
    /// <summary>
    /// Lists the devices that flow samples in one direction.
    /// </summary>
    /// <param name="direction">The direction to list.</param>
    /// <returns>
    /// The devices, in the order the platform reports them; empty when the
    /// platform offers none.
    /// </returns>
    IReadOnlyList<AudioDeviceDescriptor> GetDevices(AudioDeviceDirection direction);

    /// <summary>
    /// Finds one device by its platform identity.
    /// </summary>
    /// <param name="id">The platform identity to look for.</param>
    /// <returns>The device, or <see langword="null"/> when it is not present.</returns>
    AudioDeviceDescriptor? Find(AudioDeviceId id);
}
