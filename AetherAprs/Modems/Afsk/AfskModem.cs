// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Models.Quantities;
using AetherAprs.Modems.Aprs;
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
public sealed class AfskModem : IAprsModem, IAsyncDisposable
{
    private readonly AfskDemodulator _demodulator;
    private readonly AfskModulator _modulator;
    private readonly IAudioStreamService _audioStream;
    private readonly IAudioPlaybackService _audioPlayback;
    private readonly IPttService _ptt;
    private readonly AfskSettings _settings;
    private readonly TxTiming _txTiming;
    private readonly ILogger<AfskModem> _logger;
    private readonly Lock _lifecycleLock = new();
    private bool _started;
    private bool _disposed;

    /// <summary>
    /// The capture contract is mono, so a receiver always reports one channel; the
    /// per-port DSP worker becomes the owner of the negotiated count in M2 (ADR-0011).
    /// </summary>
    private const int CaptureChannels = 1;

    /// <summary>
    /// Initializes a new instance of <see cref="AfskModem"/>.
    /// </summary>
    /// <param name="audioStream">The audio capture source. Must not be null.</param>
    /// <param name="audioPlayback">The audio playback sink. Must not be null.</param>
    /// <param name="ptt">The PTT control. Must not be null.</param>
    /// <param name="settings">The AFSK port configuration. Must not be null.</param>
    /// <param name="loggerFactory">Optional logger factory.</param>
    /// <param name="txTiming">Optional channel-access timing helper; defaults to a shared instance.</param>
    /// <exception cref="ArgumentNullException">Thrown if any required argument is null.</exception>
    public AfskModem(
        IAudioStreamService audioStream,
        IAudioPlaybackService audioPlayback,
        IPttService ptt,
        AfskSettings settings,
        ILoggerFactory? loggerFactory = null,
        TxTiming? txTiming = null)
    {
        ArgumentNullException.ThrowIfNull(audioStream);
        ArgumentNullException.ThrowIfNull(audioPlayback);
        ArgumentNullException.ThrowIfNull(ptt);
        ArgumentNullException.ThrowIfNull(settings);

        _audioStream = audioStream;
        _audioPlayback = audioPlayback;
        _ptt = ptt;
        _settings = settings;
        _txTiming = txTiming ?? new TxTiming();
        ModemProfile profile = ResolveProfile(settings);
        _demodulator = new AfskDemodulator(SampleRate.FromDevice(audioStream.SampleRate), profile);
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
    /// block is dropped today because capture and decoding share one thread; the
    /// per-port DSP worker reports its own drops in M2 (ADR-0011). FX.25 repaired bytes
    /// stay zero until M3 installs the decoder.
    /// </remarks>
    public ModemStatistics? Statistics => new(
        _demodulator.FramesDecoded,
        _demodulator.FramesRejectedByFcs,
        _demodulator.EstimatedOffset,
        _demodulator.TimingError,
        0,
        SampleRate.FromDevice(_audioStream.SampleRate),
        CaptureChannels,
        0,
        _demodulator.OffsetLocked);

    /// <summary>
    /// Starts audio capture and the demodulation pipeline.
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

            // Subscribe before starting capture so a synchronous audio source
            // cannot dispatch samples before the handler is attached.
            _audioStream.SamplesAvailable += OnSamplesAvailable;
            _started = true;
        }

        try
        {
            _audioStream.StartCapture();
        }
        catch
        {
            lock (_lifecycleLock)
            {
                _audioStream.SamplesAvailable -= OnSamplesAvailable;
                _started = false;
            }

            throw;
        }

        _logger.LogInformation("AFSK modem started at {SampleRate} Hz.", _audioStream.SampleRate);
    }

    /// <inheritdoc/>
    public Task StopAsync()
    {
        lock (_lifecycleLock)
        {
            if (!_started)
            {
                return Task.CompletedTask;
            }

            _audioStream.SamplesAvailable -= OnSamplesAvailable;
            _started = false;
        }

        _audioStream.StopCapture();
        _logger.LogInformation("AFSK modem stopped.");

        return Task.CompletedTask;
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
        float[] samples = _modulator.Modulate(bits, SampleRate.FromDevice(_audioPlayback.SampleRate));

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

            await _audioPlayback.PlayAsync(samples, cancellationToken).ConfigureAwait(false);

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

    private void OnSamplesAvailable(object? sender, float[] samples)
    {
        try
        {
            IReadOnlyList<byte[]> frames = _demodulator.Process(samples);
            foreach (byte[] frame in frames)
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

    /// <inheritdoc/>
    /// <remarks>
    /// The audio capture source is supplied by the caller and shared with the rest
    /// of the application, so this modem stops capture but never disposes it. Only
    /// the resources this type created belong to it.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
    }
}
