// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Models.Quantities;
using AetherAprs.Modems.Aprs;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Platform;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// Top-level AFSK modem that decodes received APRS packets from a captured
/// audio stream (Bell 202 AFSK → HDLC → AX.25 → APRS) and encodes outgoing
/// packets into a played-back audio stream (APRS → AX.25 → HDLC → AFSK), with
/// optional PTT keying.
/// </summary>
/// <remarks>
/// The audio devices belong to this port alone: they arrive as open sessions and
/// are disposed with the modem (ADR-0008). The modem never opens a device, so a
/// second port can never be handed the first port's stream.
/// </remarks>
public sealed class AfskModem : IAprsModem, IAsyncDisposable
{
    /// <summary>
    /// Milliseconds of audio per capture block. The block size is derived from the
    /// negotiated rate, so a device that binds at a higher rate still produces
    /// blocks of the same duration.
    /// </summary>
    private const int CaptureBlockMilliseconds = 250;

    private readonly AfskDemodulator _demodulator;
    private readonly AfskModulator _modulator;
    private readonly IAudioCaptureSession _capture;
    private readonly IAudioPlaybackSession _playback;
    private readonly IPttService _ptt;
    private readonly AfskSettings _settings;
    private readonly TxTiming _txTiming;
    private readonly ILogger<AfskModem> _logger;
    private readonly Lock _lifecycleLock = new();
    private CancellationTokenSource? _captureCts;
    private Task? _captureTask;
    private bool _started;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="AfskModem"/>.
    /// </summary>
    /// <param name="capture">The capture session this port owns. Must not be null.</param>
    /// <param name="playback">The playback session this port owns. Must not be null.</param>
    /// <param name="ptt">The PTT control. Must not be null.</param>
    /// <param name="settings">The AFSK port configuration. Must not be null.</param>
    /// <param name="loggerFactory">Optional logger factory.</param>
    /// <param name="txTiming">Optional channel-access timing helper; defaults to a shared instance.</param>
    /// <exception cref="ArgumentNullException">Thrown if any required argument is null.</exception>
    public AfskModem(
        IAudioCaptureSession capture,
        IAudioPlaybackSession playback,
        IPttService ptt,
        AfskSettings settings,
        ILoggerFactory? loggerFactory = null,
        TxTiming? txTiming = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(playback);
        ArgumentNullException.ThrowIfNull(ptt);
        ArgumentNullException.ThrowIfNull(settings);

        _capture = capture;
        _playback = playback;
        _ptt = ptt;
        _settings = settings;
        _txTiming = txTiming ?? new TxTiming();
        ModemProfile profile = ResolveProfile(settings);
        _demodulator = new AfskDemodulator(capture.SampleRate, profile);
        _modulator = new AfskModulator(profile);
        _logger = loggerFactory?.CreateLogger<AfskModem>() ?? NullLogger<AfskModem>.Instance;
        Capabilities = new ModemCapabilities(
            [profile.Mode],
            profile.MinimumSampleRate,
            canTransmit: true,
            canKeyTransmitter: ResolveCanKeyTransmitter(settings, ptt),
            requiresNetworkConnection: false);
    }

    /// <summary>
    /// Decides whether this port keys the transmitter itself. A platform without a
    /// physical PTT control can only rely on the radio's VOX, and an operator who
    /// selected VOX asked the modem not to key at all.
    /// </summary>
    private static bool ResolveCanKeyTransmitter(AfskSettings settings, IPttService ptt) =>
        settings.PttMode switch
        {
            PttMode.Vox => false,
            PttMode.SpeakerMic => ptt.SupportsPhysicalPtt,
            _ => throw new ArgumentOutOfRangeException(
                nameof(settings), settings.PttMode, "Unknown PTT mode."),
        };

    /// <summary>
    /// Resolves the mode profile this port decodes. <see cref="AfskSettings"/> gains a
    /// mode field with the soundcard settings in M2; until then every AFSK port is the
    /// historical Bell 202 mode.
    /// </summary>
    private static ModemProfile ResolveProfile(AfskSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ModemProfiles.For(ModemMode.Bell202_1200);
    }

    /// <inheritdoc/>
    public event EventHandler<AprsPacket>? PacketReceived;

    /// <inheritdoc/>
    public event EventHandler<Exception>? ReceiveError;

    /// <inheritdoc/>
    public ModemCapabilities Capabilities { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// The counters come from the demodulator, which is the only owner of them. No
    /// block is dropped today because the capture session reads one block at a time;
    /// the per-port DSP worker reports its own drops in a later slice (ADR-0011).
    /// FX.25 repaired bytes stay zero until M3 installs the decoder.
    /// </remarks>
    public ModemStatistics? Statistics => new(
        _demodulator.FramesDecoded,
        _demodulator.FramesRejectedByFcs,
        _demodulator.EstimatedOffset,
        _demodulator.TimingError,
        0,
        _capture.SampleRate,
        _capture.ChannelCount,
        0,
        _demodulator.OffsetLocked);

    /// <summary>
    /// Starts the receive loop over the port's own capture session.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if already started.</exception>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lifecycleLock)
        {
            if (_started)
            {
                throw new InvalidOperationException("AfskModem is already started.");
            }

            _captureCts = new CancellationTokenSource();
            _started = true;

            // The loop is stored and awaited by StopAsync, so nothing is left running
            // unattended when the port closes.
            _captureTask = CaptureLoopAsync(_captureCts.Token);
        }

        _logger.LogInformation(
            "AFSK modem started at {SampleRate} Hz on device {Device}.",
            _capture.SampleRate.Value,
            _capture.BoundDevice.Value);
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        CancellationTokenSource? captureCts;
        Task? captureTask;

        lock (_lifecycleLock)
        {
            if (!_started)
            {
                return;
            }

            captureCts = _captureCts;
            captureTask = _captureTask;
            _captureCts = null;
            _captureTask = null;
            _started = false;
        }

        if (captureCts is null)
        {
            return;
        }

        await captureCts.CancelAsync().ConfigureAwait(false);
        if (captureTask is not null)
        {
            try
            {
                await captureTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on cancellation.
            }
        }

        captureCts.Dispose();
        _logger.LogInformation("AFSK modem stopped.");
    }

    /// <inheritdoc/>
    public async Task SendAsync(AprsPacket packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ObjectDisposedException.ThrowIf(_disposed, this);

        string frameKey = $"{packet.Source}|{packet.Destination}|{packet.Raw}";

        // Holdoff: skip a frame we recently transmitted so a digipeated frame is not
        // immediately re-keyed (double-transmit suppression).
        if (_txTiming.ShouldHoldOff(frameKey, DateTimeOffset.UtcNow))
        {
            _logger.LogDebug("Suppressed duplicate AFSK transmission of {Source}.", packet.Source);
            return;
        }

        // Channel access: randomized slottime + persist-aloha backoff happens before
        // keying the transmitter, giving other stations a chance to use the channel.
        TimeSpan channelAccessDelay = _txTiming.ComputeChannelAccessDelay(_settings.SlotTimeMs, _settings.Persist);
        if (channelAccessDelay > TimeSpan.Zero)
        {
            await Task.Delay(channelAccessDelay, cancellationToken).ConfigureAwait(false);
        }

        // APRS → AX.25 → HDLC → AFSK PCM.
        byte[] ax25Data = Ax25Serializer.Serialize(packet);
        byte[] bits = HdlcFramer.Encode(ax25Data);
        float[] samples = _modulator.Modulate(bits, _playback.SampleRate);

        bool pttKeyed = _settings.PttMode != PttMode.Vox;
        if (pttKeyed)
        {
            // Keying goes through the route-checked path, so a transmission started
            // while audio focus is gone or the route is being unplugged is refused
            // instead of modulating audio into the wrong sink.
            AudioTransmitBlockReason blockReason = _ptt.TryEngage();
            if (blockReason != AudioTransmitBlockReason.None)
            {
                _logger.LogWarning(
                    "AFSK transmission refused because the audio route does not permit it ({BlockReason}).",
                    blockReason);
                throw new AudioRouteBlockedException(
                    $"AFSK transmission refused because the audio route does not permit it ({blockReason}).",
                    blockReason);
            }
        }

        try
        {
            if (_settings.TxDelayMs > 0)
            {
                await Task.Delay(_settings.TxDelayMs, cancellationToken).ConfigureAwait(false);
            }

            await _playback.WriteAsync(samples, cancellationToken).ConfigureAwait(false);

            if (_settings.TxTailMs > 0)
            {
                await Task.Delay(_settings.TxTailMs, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (pttKeyed)
            {
                _ptt.Release();
            }
        }

        _txTiming.MarkTransmitted(frameKey, DateTimeOffset.UtcNow);

        _logger.LogDebug(
            "Transmitted APRS packet via AFSK: Type={PacketType}, Source={Source}",
            packet.GetType().Name,
            packet.Source);
    }

    private async Task CaptureLoopAsync(CancellationToken cancellationToken)
    {
        int blockLength = Math.Max(1, _capture.SampleRate.Value * CaptureBlockMilliseconds / 1000);
        Memory<float> buffer = new float[blockLength];

        while (!cancellationToken.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await _capture.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (read <= 0)
            {
                // The device produced no more samples; a stopped device ends the loop
                // rather than spinning on an empty read.
                return;
            }

            try
            {
                foreach (byte[] frame in _demodulator.Process(buffer.Span[..read]))
                {
                    AprsPacket packet = Ax25Parser.ParseFrame(frame);
                    PacketReceived?.Invoke(this, packet);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error decoding AFSK audio block.");
                ReceiveError?.Invoke(this, ex);
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The capture and playback sessions were opened for this port and are owned by
    /// it, so they are released here. The modem stops the receive loop before the
    /// devices close, so no read is left waiting on a released device.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        finally
        {
            await _capture.DisposeAsync().ConfigureAwait(false);
            await _playback.DisposeAsync().ConfigureAwait(false);
        }
    }
}
