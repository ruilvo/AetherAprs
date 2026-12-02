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
/// Capture session for a host that offers no audio hardware. It never produces a
/// sample and never throws: a port configured for the platform default device can
/// still be opened, and it stays silent until the platform replaces this factory.
/// </summary>
public sealed class NoOpAudioCaptureSession : IAudioCaptureSession
{
    private int _disposed;

    /// <inheritdoc/>
    public SampleRate SampleRate => SampleRate.CdAudio;

    /// <inheritdoc/>
    public int ChannelCount => 1;

    /// <inheritdoc/>
    public AudioDeviceId BoundDevice => AudioDeviceId.PlatformDefault;

    /// <inheritdoc/>
    /// <remarks>
    /// The wait is infinite rather than immediately returning zero, so a capture loop
    /// waits for a device that will never appear instead of spinning on end-of-stream.
    /// </remarks>
    public async ValueTask<int> ReadAsync(Memory<float> buffer, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(buffer.Length);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        return ValueTask.CompletedTask;
    }
}
