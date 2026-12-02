// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;

namespace AetherAprs.Services.Platform;

/// <summary>
/// Playback session for a host that offers no audio hardware: it accepts a block
/// and discards it.
/// </summary>
public sealed class NoOpAudioPlaybackSession : IAudioPlaybackSession
{
    private int _disposed;

    /// <inheritdoc/>
    public SampleRate SampleRate => SampleRate.CdAudio;

    /// <inheritdoc/>
    public int ChannelCount => 1;

    /// <inheritdoc/>
    public AudioDeviceId BoundDevice => AudioDeviceId.PlatformDefault;

    /// <inheritdoc/>
    public ValueTask WriteAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        return ValueTask.CompletedTask;
    }
}
