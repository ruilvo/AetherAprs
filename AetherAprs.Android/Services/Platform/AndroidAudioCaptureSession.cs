// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;

using Android.Media;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Android.Services.Platform;

/// <summary>
/// One Android capture device, held open for one port (ADR-0008): a mono
/// <see cref="AudioRecord"/> that produces float samples in the range roughly
/// -1..1.
/// </summary>
/// <remarks>
/// The session reports the rate, channel count and device it actually bound. The
/// device comes from <see cref="AudioRecord.RoutedDevice"/> and never from the
/// request, so a platform that ignores the preference makes that visible instead
/// of inheriting the caller's assumption.
/// </remarks>
public sealed class AndroidAudioCaptureSession : IAudioCaptureSession
{
    private const int ChannelCountValue = 1;

    private readonly AudioRecord _record;
    private readonly ILogger? _logger;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="AndroidAudioCaptureSession"/> and
    /// starts capturing.
    /// </summary>
    /// <param name="record">The initialized record this session owns.</param>
    /// <param name="sampleRate">The rate the record was opened at.</param>
    /// <param name="logger">Optional logger.</param>
    internal AndroidAudioCaptureSession(AudioRecord record, SampleRate sampleRate, ILogger? logger)
    {
        _record = record;
        _logger = logger;
        SampleRate = sampleRate;
        BoundDevice = ResolveBoundDevice(record, logger);
        _record.StartRecording();
    }

    /// <inheritdoc/>
    public SampleRate SampleRate { get; }

    /// <inheritdoc/>
    public int ChannelCount => ChannelCountValue;

    /// <inheritdoc/>
    public AudioDeviceId BoundDevice { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// The platform read blocks until samples arrive, so it runs on the thread pool
    /// and the caller's loop stays a loop over awaits.
    /// </remarks>
    public async ValueTask<int> ReadAsync(Memory<float> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentOutOfRangeException.ThrowIfZero(buffer.Length);

        short[] shorts = new short[buffer.Length];
        AudioTransferResult readResult = await Task.Run(
            () => AudioWriteLoop.ReadUpTo(
                shorts.Length,
                (offset, count) => _record.Read(shorts, offset, count),
                cancellationToken),
            cancellationToken).ConfigureAwait(false);

        if (readResult.Transferred <= 0)
        {
            if (readResult.Status is AudioTransferStatus.Failed)
            {
                _logger?.LogWarning("Audio capture stopped with a device error after {Samples} samples.",
                    readResult.Transferred);
            }

            return 0;
        }

        for (int i = 0; i < readResult.Transferred; i++)
        {
            buffer.Span[i] = shorts[i] / 32768f;
        }

        return readResult.Transferred;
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
            _record.Stop();
        }
        finally
        {
            _record.Release();
            _record.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private static AudioDeviceId ResolveBoundDevice(AudioRecord record, ILogger? logger)
    {
        AudioDeviceInfo? routed = record.RoutedDevice;
        if (routed is not null
            && AudioDeviceId.TryCreate(
                routed.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), out AudioDeviceId device))
        {
            return device;
        }

        logger?.LogWarning("AudioRecord reported no routed device; reporting the platform default instead.");
        return AudioDeviceId.PlatformDefault;
    }
}
