// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Platform;

using Android.Content;
using Android.Media;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Android.Services.Platform;

/// <summary>
/// Opens one Android audio session per port through <see cref="AudioManager"/>,
/// <see cref="AudioRecord"/> and <see cref="AudioTrack"/> (ADR-0008, ADR-0010).
/// </summary>
/// <remarks>
/// A device named by the selection is resolved through the platform and bound with
/// <c>SetPreferredDevice</c>; the session then reports what the platform actually
/// routed to. A selection that keeps the platform default binds nothing, so the
/// platform's own routing policy decides and the session still reports the result.
/// </remarks>
public sealed class AndroidAudioSessionFactory(
    AudioRoutePlatformSource audioRoute,
    AudioTransmitGate routeGate,
    ILoggerFactory? loggerFactory = null) : IAudioSessionFactory
{
    private readonly AudioManager _audioManager = (AudioManager)global::Android.App.Application.Context
            .GetSystemService(Context.AudioService)!;
    private readonly AudioRoutePlatformSource _audioRoute = audioRoute;
    private readonly AudioTransmitGate _routeGate = routeGate;
    private readonly ILoggerFactory? _loggerFactory = loggerFactory;

    private const ChannelIn CaptureChannels = ChannelIn.Mono;
    private const ChannelOut PlaybackChannels = ChannelOut.Mono;

    /// <inheritdoc/>
    public Task<IAudioCaptureSession> OpenCaptureAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        cancellationToken.ThrowIfCancellationRequested();

        AudioDeviceInfo? device = ResolveRequestedDevice(selection, AudioDeviceDirection.Input);
        SampleRate rate = NegotiateCaptureRate(selection.PreferredSampleRate, device);

        int minBufferSize = AudioRecord.GetMinBufferSize(rate.Value, CaptureChannels, Encoding.Pcm16bit);
        if (minBufferSize <= 0)
        {
            throw new AudioDeviceUnavailableException(
                $"The capture device cannot run at {rate.Value} Hz.", selection.Device);
        }

        AudioRecord record = new(
            AudioSource.Mic,
            rate.Value,
            CaptureChannels,
            Encoding.Pcm16bit,
            // A buffer larger than the minimum keeps the capture producer ahead of a
            // transiently busy consumer.
            Math.Max(minBufferSize, rate.Value / 2));

        if (record.State != State.Initialized)
        {
            record.Release();
            record.Dispose();
            throw new AudioDeviceUnavailableException(
                $"AudioRecord failed to initialize (state {record.State}).", selection.Device);
        }

        if (device is not null)
        {
            record.SetPreferredDevice(device);
        }

        return Task.FromResult<IAudioCaptureSession>(new AndroidAudioCaptureSession(
            record,
            rate,
            _loggerFactory?.CreateLogger<AndroidAudioCaptureSession>()));
    }

    /// <inheritdoc/>
    public Task<IAudioPlaybackSession> OpenPlaybackAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        cancellationToken.ThrowIfCancellationRequested();

        AudioDeviceInfo? device = ResolveRequestedDevice(selection, AudioDeviceDirection.Output);
        SampleRate rate = NegotiatePlaybackRate(selection.PreferredSampleRate, device);

        int minBufferSize = AudioTrack.GetMinBufferSize(rate.Value, PlaybackChannels, Encoding.Pcm16bit);
        if (minBufferSize <= 0)
        {
            throw new AudioDeviceUnavailableException(
                $"The playback device cannot run at {rate.Value} Hz.", selection.Device);
        }

#pragma warning disable CA1422 // Legacy ctor is the simplest way to request a streaming, mono PCM16 track.
        AudioTrack track = new(
            Stream.Music,
            rate.Value,
            PlaybackChannels,
            Encoding.Pcm16bit,
            minBufferSize,
            AudioTrackMode.Stream);
#pragma warning restore CA1422

        if (track.State != AudioTrackState.Initialized)
        {
            track.Release();
            track.Dispose();
            throw new AudioDeviceUnavailableException(
                $"AudioTrack failed to initialize (state {track.State}).", selection.Device);
        }

        if (device is not null)
        {
            track.SetPreferredDevice(device);
        }

        return Task.FromResult<IAudioPlaybackSession>(new AndroidAudioPlaybackSession(
            track,
            rate,
            _audioRoute,
            _routeGate,
            _loggerFactory?.CreateLogger<AndroidAudioPlaybackSession>()));
    }

    /// <summary>
    /// Resolves the device the selection names, or <see langword="null"/> when the
    /// platform's own default is acceptable. A name the platform does not know is
    /// refused: falling back would make the operator's choice a silent lie.
    /// </summary>
    private AudioDeviceInfo? ResolveRequestedDevice(AudioDeviceSelection selection, AudioDeviceDirection direction)
    {
        if (selection.Device is not { } requested)
        {
            return null;
        }

        if (!int.TryParse(requested.Value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out int platformId))
        {
            throw new AudioDeviceUnavailableException(
                $"'{requested.Value}' is not an audio device identity this platform issues.", requested);
        }

        GetDevicesTargets target = direction switch
        {
            AudioDeviceDirection.Input => GetDevicesTargets.Inputs,
            AudioDeviceDirection.Output => GetDevicesTargets.Outputs,
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Unknown audio direction."),
        };

        AudioDeviceInfo? device = (_audioManager.GetDevices(target) ?? [])
            .FirstOrDefault(candidate => candidate.Id == platformId);

        return device ?? throw new AudioDeviceUnavailableException(
            $"No audio device '{requested.Value}' is available for {direction}.",
            requested);
    }

    /// <summary>
    /// Picks the rate to open capture at: the requested one when the platform accepts
    /// it, otherwise the device's own highest rate, so a mode's minimum sample rate
    /// (ADR-0017) is met by fact rather than by hope.
    /// </summary>
    private static SampleRate NegotiateCaptureRate(SampleRate preferred, AudioDeviceInfo? device) =>
        NegotiateRate(preferred, device, (rate) =>
            AudioRecord.GetMinBufferSize(rate, CaptureChannels, Encoding.Pcm16bit));

    private static SampleRate NegotiatePlaybackRate(SampleRate preferred, AudioDeviceInfo? device) =>
        NegotiateRate(preferred, device, (rate) =>
            AudioTrack.GetMinBufferSize(rate, PlaybackChannels, Encoding.Pcm16bit));

    private static SampleRate NegotiateRate(
        SampleRate preferred,
        AudioDeviceInfo? device,
        Func<int, int> probe)
    {
        if (probe(preferred.Value) > 0)
        {
            return preferred;
        }

        int[]? supported = device?.GetSampleRates();
        if (supported is not null)
        {
            foreach (int rate in supported.OrderDescending())
            {
                if (rate > 0 && probe(rate) > 0 && SampleRate.TryCreate(rate, out SampleRate negotiated))
                {
                    return negotiated;
                }
            }
        }

        if (probe(SampleRate.CdAudioHertz) > 0)
        {
            return SampleRate.CdAudio;
        }

        throw new AudioDeviceUnavailableException(
            $"No sample rate between {preferred.Value} Hz and {SampleRate.CdAudioHertz} Hz is available.",
            device is null
                ? null
                : AudioDeviceId.FromPlatform(device.Id.ToString(CultureInfo.InvariantCulture)));
    }
}
