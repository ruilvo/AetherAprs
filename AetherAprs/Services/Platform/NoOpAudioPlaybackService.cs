// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using SampleRateValue = AetherAprs.Models.Quantities.SampleRate;

namespace AetherAprs.Services.Platform;

/// <summary>
/// Safe default implementation of <see cref="IAudioPlaybackService"/> for
/// platforms without audio output. Playback is a no-op that completes
/// immediately.
/// </summary>
public sealed class NoOpAudioPlaybackService : IAudioPlaybackService
{
    /// <inheritdoc/>
    public int SampleRate => SampleRateValue.CdAudio.Value;

    /// <inheritdoc/>
    public Task PlayAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
