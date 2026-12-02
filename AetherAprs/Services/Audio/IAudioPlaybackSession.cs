// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Services.Audio;

/// <summary>
/// One port's open playback device, owned by that port alone (ADR-0008).
/// </summary>
/// <remarks>
/// This is the mirror of <see cref="IAudioCaptureSession"/>: the same three device
/// facts and the same ownership, with writing in place of reading.
/// </remarks>
public interface IAudioPlaybackSession : IAsyncDisposable
{
    /// <summary>Gets the sample rate the session actually runs at.</summary>
    SampleRate SampleRate { get; }

    /// <summary>Gets the channel count the session actually delivers.</summary>
    int ChannelCount { get; }

    /// <summary>Gets the device the platform actually routed playback to.</summary>
    AudioDeviceId BoundDevice { get; }

    /// <summary>
    /// Writes one block of mono samples to the device and completes when the device
    /// has taken it.
    /// </summary>
    /// <param name="samples">The samples to write.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the block has been played.</returns>
    ValueTask WriteAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken = default);
}
