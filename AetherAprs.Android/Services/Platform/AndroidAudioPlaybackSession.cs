// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Platform;

using Android.Media;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Android.Services.Platform;

/// <summary>
/// One Android playback device, held open for one port (ADR-0008): a streaming
/// mono <see cref="AudioTrack"/> that consumes 16-bit PCM built from float
/// samples.
/// </summary>
/// <remarks>
/// Audio focus and the transmit gate stay process-wide owners: the session asks
/// them, it never keeps its own copy of the route state. The device this session
/// reports comes from <see cref="AudioTrack.RoutedDevice"/>, so a platform that
/// ignored the preferred device makes that visible.
/// </remarks>
public sealed class AndroidAudioPlaybackSession(
    AudioTrack track,
    SampleRate sampleRate,
    AudioRoutePlatformSource audioRoute,
    AudioTransmitGate routeGate,
    ILogger? logger = null) : IAudioPlaybackSession
{
    private const int ChannelCountValue = 1;

    private readonly AudioTrack _track = track;
    private readonly AudioRoutePlatformSource _audioRoute = audioRoute;
    private readonly AudioTransmitGate _routeGate = routeGate;
    private int _disposed;

    /// <inheritdoc/>
    public SampleRate SampleRate { get; } = sampleRate;

    /// <inheritdoc/>
    public int ChannelCount => ChannelCountValue;

    /// <inheritdoc/>
    public AudioDeviceId BoundDevice { get; } = ResolveBoundDevice(track, logger);

    /// <inheritdoc/>
    /// <remarks>
    /// A block is only played while the route permits transmission, and the route is
    /// revalidated before every chunk, because a frame can outlast the focus or the
    /// headset it started on.
    /// </remarks>
    public async ValueTask WriteAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (samples.IsEmpty)
        {
            return;
        }

        await PlayBlockAsync(samples, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The device is released even when stopping it fails, so a device that refuses to
    /// stop cannot be left open. Disposal is idempotent: a second call does nothing.
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        try
        {
            _track.Stop();
        }
        finally
        {
            _track.Release();
            _track.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private static AudioDeviceId ResolveBoundDevice(AudioTrack track, ILogger? logger)
    {
        AudioDeviceInfo? routed = track.RoutedDevice;
        if (routed is not null
            && AudioDeviceId.TryCreate(
                routed.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), out AudioDeviceId device))
        {
            return device;
        }

        logger?.LogWarning("AudioTrack reported no routed device; reporting the platform default instead.");
        return AudioDeviceId.PlatformDefault;
    }

    private async Task PlayBlockAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken)
    {
        // The PTT path already holds audio focus and authorized this generation
        // when the operator keyed; a VOX transmission owns focus for its burst.
        bool ownsFocus = false;

        try
        {
            if (!_routeGate.IsKeyed)
            {
                if (!_audioRoute.TryAcquireAudioFocus())
                {
                    throw new AudioRouteBlockedException(
                        "Audio route does not permit playback (FocusLost).",
                        AudioTransmitBlockReason.FocusLost);
                }

                ownsFocus = true;
            }

            // Refuse to open the sink for a route that is being torn down or has no
            // audio focus; the snapshot is read from the platform observation rather
            // than a value the caller could have fabricated.
            AudioTransmitBlockReason blockReason = _routeGate.TryKey(_audioRoute.CurrentSnapshot);
            if (blockReason != AudioTransmitBlockReason.None)
            {
                throw new AudioRouteBlockedException(
                    $"Audio route does not permit playback ({blockReason}).",
                    blockReason);
            }

            await WriteBlockAsync(samples, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Release the authorization before the PTT release, so the next
            // transmission authorizes a fresh generation.
            _routeGate.Release();

            if (ownsFocus)
            {
                _audioRoute.ReleaseAudioFocus();
            }
        }
    }

    private async Task WriteBlockAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken)
    {
        short[] shorts = ToPcm16(samples.Span);

        // The head position is used as a completion counter, so the offset it started
        // at is remembered rather than assumed to be zero.
        long startPosition = _track.PlaybackHeadPosition;
        _track.Play();

        AudioTransferResult writeResult = AudioWriteLoop.WriteAll(
            shorts.Length,
            (offset, count) => _track.Write(shorts, offset, count),
            // A frame can outlast the route it started on, so the sink is revalidated
            // before every chunk against the live platform observation.
            () => _routeGate.CheckBeforeTransmit(_audioRoute.CurrentSnapshot),
            cancellationToken);

        if (writeResult.Status == AudioTransferStatus.Aborted)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (writeResult.IsBlocked)
        {
            // Unkey and drop the frame: playing the remainder would put modulated
            // audio on a route the operator never authorized.
            _track.Stop();
            throw new AudioRouteBlockedException(
                $"Audio playback stopped after {writeResult.Transferred} of {shorts.Length} samples ({writeResult.BlockReason}).",
                writeResult.BlockReason);
        }

        if (!writeResult.IsComplete)
        {
            _track.Stop();
            throw new InvalidOperationException(
                $"AudioTrack accepted {writeResult.Transferred} of {shorts.Length} samples ({writeResult.Status}).");
        }

        try
        {
            // Await completion: the head advances as the buffer plays, so the block is
            // not finished until the head has moved by the whole frame count.
            while (_track.PlaybackHeadPosition - startPosition < shorts.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            _track.Stop();
            throw;
        }

        _track.Stop();
    }

    private static short[] ToPcm16(ReadOnlySpan<float> samples)
    {
        short[] shorts = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            float clamped = Math.Clamp(samples[i], -1f, 1f);
            shorts[i] = (short)(clamped * short.MaxValue);
        }

        return shorts;
    }
}
