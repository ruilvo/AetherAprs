// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Audio;

namespace AetherAprs.Services.Platform;

/// <summary>
/// Session factory for a host that offers no audio hardware. The platform default
/// device yields a silent session; a device named by identity does not exist here,
/// so it is refused by name instead of silently falling back to the default.
/// </summary>
public sealed class NoOpAudioSessionFactory : IAudioSessionFactory
{
    /// <inheritdoc/>
    public Task<IAudioCaptureSession> OpenCaptureAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken = default)
    {
        EnsureDefault(selection);

        return Task.FromResult<IAudioCaptureSession>(new NoOpAudioCaptureSession());
    }

    /// <inheritdoc/>
    public Task<IAudioPlaybackSession> OpenPlaybackAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken = default)
    {
        EnsureDefault(selection);

        return Task.FromResult<IAudioPlaybackSession>(new NoOpAudioPlaybackSession());
    }

    private static void EnsureDefault(AudioDeviceSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);

        if (selection.Device is { } device)
        {
            throw new AudioDeviceUnavailableException(
                $"No audio device '{device.Value}' is available on this platform.",
                device);
        }
    }
}
