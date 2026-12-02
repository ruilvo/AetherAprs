// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading.Tasks;

using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Modems;
using AetherAprs.Services.Packets;
using AetherAprs.Transports.Kiss;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Ports;

public sealed class PortPacketTransmittedEventArgs(Guid portId, AprsPacket packet) : EventArgs
{
    public Guid PortId { get; } = portId;

    public AprsPacket Packet { get; } = packet;
}

public sealed class PortTransportFaultEventArgs(Guid portId, Exception exception) : EventArgs
{
    public Guid PortId { get; } = portId;

    public Exception Exception { get; } = exception;
}

/// <summary>
/// One connection-stage report for a configured port, so a consumer can show where
/// a connect attempt stopped instead of a bare failure.
/// </summary>
public sealed class PortConnectionProgressEventArgs(Guid portId, KissConnectionProgress progress) : EventArgs
{
    public Guid PortId { get; } = portId;

    public KissConnectionProgress Progress { get; } = progress;
}

/// <summary>
/// The runtime observations a port produces: transmission, transport faults, KISS
/// connection progress, and the counters that explain what was dropped before it
/// could be published.
/// </summary>
/// <remarks>
/// This is the only surface presentation and diagnostics read. It is separate from
/// <see cref="IPortService"/> so a consumer never has to downcast the port façade to
/// reach telemetry, and never gains the ability to configure or drive a port as a
/// side effect of reading what it is doing.
/// </remarks>
public interface IRuntimePortTelemetry
{
    /// <summary>Raised after a packet left a port, whichever producer queued it.</summary>
    event EventHandler<PortPacketTransmittedEventArgs>? PacketTransmitted;

    /// <summary>Raised when a running modem reports a receive-side fault.</summary>
    event EventHandler<PortTransportFaultEventArgs>? TransportFaulted;

    /// <summary>
    /// Raised while a port's transport is being brought up, so a page can show the
    /// stage the attempt reached instead of a generic failure.
    /// </summary>
    event EventHandler<PortConnectionProgressEventArgs>? ConnectionProgress;

    /// <summary>
    /// Records that <paramref name="packet"/> was transmitted on <paramref name="portId"/>.
    /// </summary>
    void ReportTransmitted(Guid portId, AprsPacket packet);

    /// <summary>
    /// Number of inbound packets dropped before publication for a port, because the
    /// ingest queue was full or the packet could not be persisted.
    /// </summary>
    long GetDroppedPacketCount(Guid portId);

    /// <summary>
    /// Number of forwarding candidates received on a port that were never
    /// transmitted, because the relay queue was full, the candidate aged out, or
    /// the route was no longer available.
    /// </summary>
    long GetDroppedForwardCount(Guid portId);

    /// <summary>
    /// The last connection report recorded for the port, or <see langword="null"/>
    /// when it never negotiated a KISS transport. A port that is currently stopped
    /// still reports the stage its last attempt stopped at.
    /// </summary>
    KissConnectionProgress? GetConnectionProgress(Guid portId);

    /// <summary>
    /// The receiver statistics of the port's running modem, or <see langword="null"/>
    /// when the port has no session or its modem decodes no audio.
    /// </summary>
    ModemStatistics? GetStatistics(Guid portId);
}

/// <summary>
/// The single owner of the port runtime telemetry surface.
/// </summary>
/// <remarks>
/// <para>
/// Every observation has one producer and one publication point: the session manager
/// reports transport faults and connection progress, the forwarding relay reports the
/// packets it transmitted, and the port façade reports the packets it sent directly.
/// This type fans them out, so a throwing subscriber can never turn a transmitted
/// packet into a reported failure.
/// </para>
/// <para>
/// The counters are read through to their owners instead of being copied here: a copy
/// would be a second source of truth for the same number.
/// </para>
/// </remarks>
internal sealed class PortRuntimeTelemetry : IRuntimePortTelemetry, IAsyncDisposable
{
    private readonly IPortSessionManager _sessionManager;
    private readonly IPacketIngestPipeline _ingestPipeline;
    private readonly IDigipeatRouter _digipeatRouter;
    private readonly ILogger<PortRuntimeTelemetry> _logger;
    private bool _disposed;

    public PortRuntimeTelemetry(
        IPortSessionManager sessionManager,
        IPacketIngestPipeline ingestPipeline,
        IDigipeatRouter digipeatRouter,
        ILogger<PortRuntimeTelemetry> logger)
    {
        ArgumentNullException.ThrowIfNull(sessionManager);
        ArgumentNullException.ThrowIfNull(ingestPipeline);
        ArgumentNullException.ThrowIfNull(digipeatRouter);
        ArgumentNullException.ThrowIfNull(logger);

        _sessionManager = sessionManager;
        _ingestPipeline = ingestPipeline;
        _digipeatRouter = digipeatRouter;
        _logger = logger;

        _sessionManager.TransportFaulted += OnTransportFaulted;
        _sessionManager.ConnectionProgress += OnConnectionProgress;
        _digipeatRouter.PacketForwarded += OnPacketForwarded;
    }

    /// <inheritdoc />
    public event EventHandler<PortPacketTransmittedEventArgs>? PacketTransmitted;

    /// <inheritdoc />
    public event EventHandler<PortTransportFaultEventArgs>? TransportFaulted;

    /// <inheritdoc />
    public event EventHandler<PortConnectionProgressEventArgs>? ConnectionProgress;

    /// <inheritdoc />
    public long GetDroppedPacketCount(Guid portId) => _ingestPipeline.GetDroppedPacketCount(portId);

    /// <inheritdoc />
    public long GetDroppedForwardCount(Guid portId) => _digipeatRouter.GetDiscardedCandidateCount(portId);

    /// <inheritdoc />
    public KissConnectionProgress? GetConnectionProgress(Guid portId) =>
        _sessionManager.GetConnectionProgress(portId);

    /// <inheritdoc />
    public ModemStatistics? GetStatistics(Guid portId) =>
        _sessionManager.GetStatistics(portId);

    /// <inheritdoc />
    public void ReportTransmitted(Guid portId, AprsPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);

        try
        {
            PacketTransmitted?.Invoke(this, new PortPacketTransmittedEventArgs(portId, packet));
        }
        catch (Exception exception)
        {
            // A subscriber that throws must not make a transmitted packet look like a
            // failed transmission to the producer that just queued it.
            _logger.LogError(exception, "PacketTransmitted subscriber failed for port {PortId}.", portId);
        }

        _logger.LogDebug(
            "Transmitted APRS packet on port {PortId}, Type={PacketType}.",
            portId,
            packet.GetType().Name);
    }

    private void OnPacketForwarded(object? sender, PortPacketTransmittedEventArgs args) =>
        ReportTransmitted(args.PortId, args.Packet);

    private void OnTransportFaulted(object? sender, PortTransportFaultEventArgs args)
    {
        try
        {
            TransportFaulted?.Invoke(this, args);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "TransportFaulted subscriber failed for port {PortId}.", args.PortId);
        }
    }

    private void OnConnectionProgress(object? sender, PortConnectionProgressEventArgs args)
    {
        try
        {
            ConnectionProgress?.Invoke(this, args);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "ConnectionProgress subscriber failed for port {PortId}.", args.PortId);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _sessionManager.TransportFaulted -= OnTransportFaulted;
        _sessionManager.ConnectionProgress -= OnConnectionProgress;
        _digipeatRouter.PacketForwarded -= OnPacketForwarded;
        return ValueTask.CompletedTask;
    }
}
