// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Modems.Kiss;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherAprs.Modems.Aprs;

/// <summary>
/// APRS-dedicated wrapper over the KISS modem.
///
/// Provides high-level APRS packet send/receive over a KISS modem.
/// Takes a <see cref="KissModem"/> via constructor injection — does NOT
/// instantiate it or own its disposal. Disposing the wrapper only stops
/// the receive loop without disposing the underlying KISS modem.
/// </summary>
public sealed class AprsRfModem : IAprsModem, IAsyncDisposable
{
    private readonly KissModem _kissModem;
    private readonly ILogger<AprsRfModem> _logger;
    private bool _started;

    /// <summary>
    /// Initializes a new instance of <see cref="AprsRfModem"/>.
    /// </summary>
    /// <param name="kissModem">The underlying KISS modem. Must not be null.</param>
    /// <param name="loggerFactory">Optional logger factory.</param>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="kissModem"/> is null.</exception>
    public AprsRfModem(KissModem kissModem, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(kissModem);
        _kissModem = kissModem;
        _logger = loggerFactory?.CreateLogger<AprsRfModem>() ?? NullLogger<AprsRfModem>.Instance;
    }

    /// <summary>
    /// Raised when a valid APRS packet has been received and parsed.
    /// Switch on <see cref="AprsPacket"/> for the concrete type:
    /// <c>PositionPacket</c>, <c>MessagePacket</c>, <c>StatusPacket</c>,
    /// <c>WeatherPacket</c>, or <c>UnknownPacket</c>.
    /// </summary>
    public event EventHandler<AprsPacket>? PacketReceived;

    /// <summary>
    /// Raised when an error occurs during packet reception or parsing.
    /// </summary>
    public event EventHandler<Exception>? ReceiveError;

    /// <summary>
    /// A KISS port hands bytes to, and takes bytes from, a TNC that owns the modem,
    /// so this layer decodes no samples and the TNC keys the transmitter.
    /// </summary>
    public ModemCapabilities Capabilities => ModemCapabilities.NoLocalDecoder;

    /// <inheritdoc />
    /// <remarks>A KISS radio decodes no audio, so it has no receiver statistics.</remarks>
    public ModemStatistics? Statistics => null;

    /// <summary>
    /// Starts the modem's receive loop and hooks the underlying KISS modem events.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if already started.</exception>
    public void Start()
    {
        if (_started)
        {
            throw new InvalidOperationException("AprsRfModem is already started.");
        }

        // Subscribe before starting the inner modem: a synchronous stream can
        // dispatch frames during Start() itself. If Start() throws, detach the
        // handlers again so a later successful Start does not double-deliver.
        _kissModem.FrameReceived += OnKissFrameReceived;
        _kissModem.ReceiveError += OnKissReceiveError;

        try
        {
            _kissModem.Start();
        }
        catch
        {
            _kissModem.FrameReceived -= OnKissFrameReceived;
            _kissModem.ReceiveError -= OnKissReceiveError;
            throw;
        }

        _started = true;
        _logger.LogInformation("APRS RF modem started.");
    }

    /// <summary>
    /// Stops the modem's receive loop and unhooks KISS modem events.
    /// </summary>
    /// <returns>A task that completes when the receive loop has stopped.</returns>
    public async Task StopAsync()
    {
        if (!_started)
        {
            return;
        }

        _kissModem.FrameReceived -= OnKissFrameReceived;
        _kissModem.ReceiveError -= OnKissReceiveError;

        await _kissModem.StopAsync().ConfigureAwait(false);

        _started = false;
        _logger.LogInformation("APRS RF modem stopped.");
    }

    /// <summary>
    /// Encodes and sends an <see cref="AprsPacket"/> over the air.
    /// Serializes using AX.25 and wraps in a KISS frame.
    /// </summary>
    /// <param name="packet">The APRS packet to send.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>A task that completes when the packet has been written to the stream.</returns>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="packet"/> is null.</exception>
    public Task SendAsync(AprsPacket packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);

        byte[] ax25Data = Ax25Serializer.Serialize(packet);
        KissFrame kissFrame = new((byte)KissCommandType.DataFrame, ax25Data);
        _logger.LogDebug(
            "Sending APRS packet via RF: Type={PacketType}, Source={Source}",
            packet.GetType().Name,
            packet.Source);
        return _kissModem.SendAsync(kissFrame, cancellationToken);
    }

    /// <summary>
    /// Stops the receive loop without disposing the underlying KISS modem.
    /// </summary>
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void OnKissFrameReceived(object? sender, KissFrame frame)
    {
        if (frame.CommandType != KissCommandType.DataFrame)
        {
            return;
        }

        try
        {
            AprsPacket packet = Ax25Parser.ParseFrame(frame.Data);
            if (packet is UnknownPacket unknown)
            {
                _logger.LogWarning(
                    "Parsed unknown APRS packet from {Source}: {Raw}",
                    unknown.Source,
                    unknown.Raw);
            }
            else
            {
                _logger.LogDebug(
                    "Parsed APRS packet Type={PacketType} from {Source}",
                    packet.GetType().Name,
                    packet.Source);
            }
            PacketReceived?.Invoke(this, packet);
        }
        catch (Exception ex)
        {
            ReceiveError?.Invoke(this, ex);
        }
    }

    private void OnKissReceiveError(object? sender, Exception ex) => ReceiveError?.Invoke(this, ex);
}
