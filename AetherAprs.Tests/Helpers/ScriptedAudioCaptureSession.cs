// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;

namespace AetherAprs.Tests.Helpers;

/// <summary>
/// A capture session a test drives block by block, so a modem sees exactly the
/// samples the test wants decoded and nothing else.
/// </summary>
/// <remarks>
/// A block larger than the caller's buffer is delivered in as many reads as it
/// takes, which is what a real device does when a frame outlasts the read buffer.
/// </remarks>
internal sealed class ScriptedAudioCaptureSession : IAudioCaptureSession
{
    /// <summary>The rate every scripted session runs at unless a case says otherwise.</summary>
    public const int DefaultSampleRateHz = 48000;

    private readonly Channel<float[]> _blocks = Channel.CreateUnbounded<float[]>();
    private float[] _current = [];
    private int _position;
    private int _disposed;

    public ScriptedAudioCaptureSession(int sampleRate = DefaultSampleRateHz)
    {
        SampleRate = SampleRate.FromDevice(sampleRate);
        BoundDevice = AudioDeviceId.PlatformDefault;
    }

    public SampleRate SampleRate { get; }

    public int ChannelCount => 1;

    public AudioDeviceId BoundDevice { get; }

    /// <summary>Gets how many times the session was disposed, to prove idempotence.</summary>
    public int DisposeCount { get; private set; }

    /// <summary>Queues one block of samples for the next read to consume.</summary>
    /// <param name="samples">The samples to deliver.</param>
    public void Enqueue(float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        _blocks.Writer.TryWrite(samples);
    }

    /// <summary>Ends the stream, so a waiting read reports that no more samples exist.</summary>
    public void Complete() => _blocks.Writer.TryComplete();

    public async ValueTask<int> ReadAsync(Memory<float> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (_position >= _current.Length)
        {
            while (await _blocks.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_blocks.Reader.TryRead(out float[]? block) && block.Length > 0)
                {
                    _current = block;
                    _position = 0;
                    break;
                }
            }

            if (_position >= _current.Length)
            {
                return 0;
            }
        }

        int count = Math.Min(buffer.Length, _current.Length - _position);
        _current.AsSpan(_position, count).CopyTo(buffer.Span);
        _position += count;
        return count;
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        Interlocked.Exchange(ref _disposed, 1);
        _blocks.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
