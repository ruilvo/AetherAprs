// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;

namespace AetherAprs.Tests.Helpers;

/// <summary>
/// A playback session that records what the modem wrote, so a test can assert on
/// the modulated samples instead of on a device.
/// </summary>
internal sealed class RecordingAudioPlaybackSession : IAudioPlaybackSession
{
    private readonly Action<ReadOnlyMemory<float>>? _onWrite;

    public RecordingAudioPlaybackSession(int sampleRate = 48000, Action<ReadOnlyMemory<float>>? onWrite = null)
    {
        SampleRate = SampleRate.FromDevice(sampleRate);
        BoundDevice = AudioDeviceId.PlatformDefault;
        _onWrite = onWrite;
    }

    public SampleRate SampleRate { get; }

    public int ChannelCount => 1;

    public AudioDeviceId BoundDevice { get; }

    /// <summary>Gets the blocks the modem wrote, in order.</summary>
    public List<ReadOnlyMemory<float>> Blocks { get; } = [];

    /// <summary>Gets or sets an exception to throw instead of accepting a block.</summary>
    public Exception? WriteException { get; set; }

    public ValueTask WriteAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken = default)
    {
        if (WriteException is not null)
        {
            throw WriteException;
        }

        Blocks.Add(samples);
        _onWrite?.Invoke(samples);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
