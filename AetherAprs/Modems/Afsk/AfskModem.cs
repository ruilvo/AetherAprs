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
using AetherAprs.Modems.Fx25;
using AetherAprs.Services.Audio;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// Top-level AFSK modem that decodes received APRS packets from a captured
/// audio stream (Bell 202 AFSK ÔåÆ HDLC ÔåÆ AX.25 ÔåÆ APRS) and encodes outgoing
/// packets into a played-back audio stream (APRS ÔåÆ AX.25 ÔåÆ HDLC ÔåÆ AFSK), with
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

    /// <summary>
    /// Blocks the ring may hold between the capture loop and the decode loop: about two
    /// seconds of audio at the block duration above, which absorbs a decode hiccup
    /// without holding a stale transmission.
    /// </summary>
    private const int RingCapacityBlocks = 8;

    private readonly AfskDemodulator? _demodulator;
    private readonly AfskModulator? _modulator;
    private readonly G3ruh.BasebandFskDemodulator? _basebandDemodulator;
    private readonly G3ruh.BasebandFskModulator? _basebandModulator;
    private readonly IAudioCaptureSession _capture;
    private readonly IAudioPlaybackSession _playback;
    private readonly IPttKeyer _keyer;
    private readonly SoundcardSettings _settings;
    private readonly TxTiming _txTiming;
    private readonly ILogger<AfskModem> _logger;
    private readonly Lock _lifecycleLock = new();
    private CancellationTokenSource? _captureCts;
    private Task? _captureTask;
    private ModemDspWorker? _dspWorker;
    private bool _started;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="AfskModem"/>.
    /// </summary>
    /// <param name="capture">The capture session this port owns. Must not be null.</param>
    /// <param name="playback">The playback session this port owns. Must not be null.</param>
    /// <param name="keyer">
    /// The per-port PTT keyer this modem keys with. Must not be null. It is disposed
    /// with the modem, and its <see cref="IPttKeyer.Capabilities"/> are what the modem
    /// reports as <see cref="ModemCapabilities.CanKeyTransmitter"/>.
    /// </param>
    /// <param name="settings">The AFSK port configuration. Must not be null.</param>
    /// <param name="loggerFactory">Optional logger factory.</param>
    /// <param name="txTiming">Optional channel-access timing helper; defaults to a shared instance.</param>
    /// <exception cref="ArgumentNullException">Thrown if any required argument is null.</exception>
    public AfskModem(
        IAudioCaptureSession capture,
        IAudioPlaybackSession playback,
        IPttKeyer keyer,
        SoundcardSettings settings,
        ILoggerFactory? loggerFactory = null,
        TxTiming? txTiming = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(playback);
        ArgumentNullException.ThrowIfNull(keyer);
        ArgumentNullException.ThrowIfNull(settings);

        _capture = capture;
        _playback = playback;
        _keyer = keyer;
        _settings = settings;
        _txTiming = txTiming ?? new TxTiming();
        ModemProfile profile = ResolveProfile(settings);
        if (profile.Deviation.Value > 0.0)
        {
            // G3RUH baseband is a different front end, selected from the profile (ADR-0018):
            // it is not AFSK and must not be routed through the tone modulator.
            _basebandDemodulator = new G3ruh.BasebandFskDemodulator(capture.SampleRate, profile);
            _basebandModulator = new G3ruh.BasebandFskModulator(profile);
            _demodulator = null;
            _modulator = null;
        }
        else
        {
            _demodulator = new AfskDemodulator(capture.SampleRate, profile);
            _modulator = new AfskModulator(profile);
            _basebandDemodulator = null;
            _basebandModulator = null;
        }

        _logger = loggerFactory?.CreateLogger<AfskModem>() ?? NullLogger<AfskModem>.Instance;
        Capabilities = new ModemCapabilities(
            [profile.Mode],
            profile.MinimumSampleRate,
            canTransmit: true,
            canKeyTransmitter: ResolveCanKeyTransmitter(settings, keyer),
            requiresNetworkConnection: false);
    }

    /// <summary>
    /// Decides whether this port keys the transmitter itself. A keyer that cannot key,
    /// or an operator who selected VOX, means the modem does not key at all: VOX asked
    /// it not to, and a keyer with no physical mechanism cannot.
    /// </summary>
    private static bool ResolveCanKeyTransmitter(SoundcardSettings settings, IPttKeyer keyer) =>
        settings.PttMode switch
        {
            PttMode.Vox => false,
            PttMode.SpeakerMic => keyer.Capabilities.CanKey,
            _ => throw new ArgumentOutOfRangeException(
                nameof(settings), settings.PttMode, "Unknown PTT mode."),
        };

    /// <summary>
    /// Resolves the mode profile this port decodes and transmits. The profile is the one
    /// the port's settings name, moved by the operator's tuning offset so that receive and
    /// transmit share a single resolved value (ADR-0004, ADR-0015): the modulator and the
    /// demodulator both read their tone pair from the profile this returns.
    /// </summary>
    private static ModemProfile ResolveProfile(SoundcardSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ModemProfiles.For(settings.Mode).WithTuneOffset(settings.TuneOffset);
    }

    /// <inheritdoc/>
    public event EventHandler<AprsPacket>? PacketReceived;

    /// <inheritdoc/>
    public event EventHandler<Exception>? ReceiveError;

    /// <inheritdoc/>
    public ModemCapabilities Capabilities { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// The counters come from the demodulator, which is the only owner of them, and the
    /// drop count from the DSP worker's ring (ADR-0011).
    /// </remarks>
    public ModemStatistics? Statistics => _basebandDemodulator is { } baseband
        ? new(
            baseband.FramesDecoded,
            baseband.FramesRejectedByFcs,
            FrequencyOffset.Zero,
            baseband.TimingError,
            _dspWorker?.DroppedBlocks ?? 0,
            _capture.SampleRate,
            _capture.ChannelCount,
            baseband.Fx25CorrectedBytes,
            tuningLocked: false,
            baseband.SymbolConfidence)
        : new(
            _demodulator!.FramesDecoded,
            _demodulator.FramesRejectedByFcs,
            _demodulator.EstimatedOffset,
            _demodulator.TimingError,
            _dspWorker?.DroppedBlocks ?? 0,
            _capture.SampleRate,
            _capture.ChannelCount,
            _demodulator.Fx25CorrectedBytes,
            _demodulator.OffsetLocked,
            _demodulator.Confidence);

    /// <summary>
    /// Starts the decode loop and then the receive loop over the port's own capture
    /// session.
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

            // Decoding runs on the worker's loop, so the capture loop only copies
            // samples into the ring and never demodulates on the device's callback path.
            SampleRing ring = new(RingCapacityBlocks);
            ModemDspWorker dspWorker = new(ring, ProcessBlock);
            _dspWorker = dspWorker;
            dspWorker.Start();

            _started = true;

            // The loop is stored and awaited by StopAsync, so nothing is left running
            // unattended when the port closes.
            _captureTask = CaptureLoopAsync(ring, _captureCts.Token);
        }

        _logger.LogInformation(
            "AFSK modem started at {SampleRate} Hz on device {Device}.",
            _capture.SampleRate.Value,
            _capture.BoundDevice.Value);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The receive loop stops first, so no further block is offered, and the decode loop
    /// is then drained before the modem reports that it stopped.
    /// </remarks>
    public async Task StopAsync()
    {
        CancellationTokenSource? captureCts;
        Task? captureTask;
        ModemDspWorker? dspWorker;

        lock (_lifecycleLock)
        {
            if (!_started)
            {
                return;
            }

            captureCts = _captureCts;
            captureTask = _captureTask;
            dspWorker = _dspWorker;
            _captureCts = null;
            _captureTask = null;
            _dspWorker = null;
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

        if (dspWorker is not null)
        {
            await dspWorker.DisposeAsync().ConfigureAwait(false);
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

        // APRS → AX.25 → HDLC → PCM (AFSK tones, or G3RUH baseband when the profile is baseband).
        byte[] ax25Data = Ax25Serializer.Serialize(packet);
        byte[] bits = BuildTransmitBits(ax25Data, _settings.Fx25);
        float[] samples = _basebandModulator is { } baseband
            ? baseband.Modulate(bits, _playback.SampleRate)
            : _modulator!.Modulate(bits, _playback.SampleRate);

        bool pttKeyed = _settings.PttMode != PttMode.Vox;
        if (pttKeyed)
        {
            // Keying goes through the keyer, so a transmission started while the route
            // is gone or the radio refuses is refused with a typed
            // AudioRouteBlockedException instead of modulating audio into a sink
            // nobody keyed.
            await _keyer.KeyAsync(cancellationToken).ConfigureAwait(false);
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
                // Unkey without the send token: a cancelled send must still release the
                // transmitter, or the channel stays jammed.
                await _keyer.UnkeyAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        _txTiming.MarkTransmitted(frameKey, DateTimeOffset.UtcNow);

        _logger.LogDebug(
            "Transmitted APRS packet via AFSK: Type={PacketType}, Source={Source}",
            packet.GetType().Name,
            packet.Source);
    }

    /// <summary>
    /// Serializes an AX.25 frame into the HDLC bit stream to modulate: plain when the
    /// port has not opted into FX.25, wrapped in an FX.25 block when it has (ADR-0014).
    /// </summary>
    /// <remarks>
    /// The plain branch is exactly the call M2 made, so a port with the setting off
    /// produces the same bits it always did. The FX.25 branch frames the wrapped block
    /// with <see cref="HdlcFramer.Frame"/> rather than <see cref="HdlcFramer.Encode"/>
    /// because the block already carries the protected frame's FCS inside its parity and
    /// a second checksum would make it look like a plain AX.25 frame.
    /// </remarks>
    internal static byte[] BuildTransmitBits(ReadOnlySpan<byte> ax25Frame, Fx25Settings? fx25) =>
        fx25 is { TransmitEnabled: true }
            ? HdlcFramer.Frame(Fx25Encoder.Wrap(ax25Frame, Fx25Encoder.TransmitBlockSize))
            : HdlcFramer.Encode(ax25Frame);

    private async Task CaptureLoopAsync(SampleRing ring, CancellationToken cancellationToken)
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

            // The device's path only hands the block over. Decoding runs on the DSP
            // worker, so a slow decode costs dropped blocks instead of stalled capture.
            ring.TryWrite(buffer.Span[..read]);
        }
    }

    private void ProcessBlock(float[] block)
    {
        try
        {
            foreach (byte[] frame in _basebandDemodulator is { } baseband
                ? baseband.Process(block)
                : _demodulator!.Process(block))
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
    /// The capture and playback sessions were opened for this port and are owned by
    /// it, so they are released here. The modem stops the receive loop before the
    /// devices close, so no read is left waiting on a released device. The keyer is
    /// disposed too: its disposal unkeys a still-keyed transmitter (ADR-0012).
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
            await _keyer.DisposeAsync().ConfigureAwait(false);
            await _capture.DisposeAsync().ConfigureAwait(false);
            await _playback.DisposeAsync().ConfigureAwait(false);
        }
    }
}
