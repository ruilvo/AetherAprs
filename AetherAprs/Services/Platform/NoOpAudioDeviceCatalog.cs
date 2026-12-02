// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Services.Audio;

namespace AetherAprs.Services.Platform;

/// <summary>
/// Safe default implementation of <see cref="IAudioDeviceCatalog"/> for a
/// platform that exposes no audio devices to the application. The catalog is
/// inert rather than failing, so a port can still be configured for the default
/// device.
/// </summary>
public sealed class NoOpAudioDeviceCatalog : IAudioDeviceCatalog
{
    private static readonly IReadOnlyList<AudioDeviceDescriptor> NoDevices =
        Array.Empty<AudioDeviceDescriptor>();

    /// <inheritdoc/>
    public IReadOnlyList<AudioDeviceDescriptor> GetDevices(AudioDeviceDirection direction) => NoDevices;

    /// <inheritdoc/>
    public AudioDeviceDescriptor? Find(AudioDeviceId id) => null;
}
