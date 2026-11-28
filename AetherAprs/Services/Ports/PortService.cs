// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Contracts;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Transports.Kiss;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Ports;

/// <summary>
/// Compatibility façade over the port runtime. Configured ports belong to
/// <see cref="IPortConfigurationService"/>, running sessions to
/// <see cref="IPortSessionManager"/>, the inbound queue to
/// <see cref="IPacketIngestPipeline"/>, and the forwarding queue to
/// <see cref="IDigipeatRouter"/>. This type converges those parts: it applies
/// operator intent, forwards observations to consumers, and keeps the
/// keep-alive reason aligned with the running set.
/// </summary>
public class PortService : IPortService, IPortServiceTelemetry, IAsyncDisposable
{
    private readonly IPortConfigurationService _configuration;
    private readonly IPortSessionManager _sessionManager;
    private readonly IPortSessionSupervisor _supervisor;
    private readonly IPortTransmitPolicy _transmitPolicy;
    private readonly IPacketIngestPipeline _ingestPipeline;
    private readonly IDigipeatRouter _digipeatRouter;
    private readonly ILogger<PortService> _logger;
    private readonly IKeepAliveService _keepAliveService;
    private readonly IPortPermissionPrompter? _permissionPrompter;

    private bool _disposed;

    public PortService(
        IPortConfigurationService configuration,
        IPortSessionManager sessionManager,
        IPortSessionSupervisor supervisor,
        IPortTransmitPolicy transmitPolicy,
        IPacketIngestPipeline ingestPipeline,
        IDigipeatRouter digipeatRouter,
        ILogger<PortService> logger,
        IKeepAliveService keepAliveService,
        IPortPermissionPrompter? permissionPrompter = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(sessionManager);
        ArgumentNullException.ThrowIfNull(supervisor);
        ArgumentNullException.ThrowIfNull(transmitPolicy);
        ArgumentNullException.ThrowIfNull(ingestPipeline);
        ArgumentNullException.ThrowIfNull(digipeatRouter);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(keepAliveService);

        _configuration = configuration;
        _sessionManager = sessionManager;
        _supervisor = supervisor;
        _transmitPolicy = transmitPolicy;
        _ingestPipeline = ingestPipeline;
        _digipeatRouter = digipeatRouter;
        _logger = logger;
        _keepAliveService = keepAliveService;
        _permissionPrompter = permissionPrompter;

        _configuration.PortsChanged += OnPortsChanged;
        _sessionManager.PacketReceived += OnSessionPacketReceived;
        _sessionManager.TransportFaulted += OnSessionTransportFaulted;
        _sessionManager.ConnectionProgress += OnSessionConnectionProgress;
        _ingestPipeline.PacketStored += OnPacketStored;
        _digipeatRouter.PacketForwarded += OnPacketForwarded;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default) =>
        await _configuration.InitializeAsync(cancellationToken).ConfigureAwait(false);

    public IReadOnlyList<PortConfig> Ports => _configuration.GetPorts();

    public event EventHandler? PortsChanged;

    public event EventHandler<PortPacketReceivedEventArgs>? PacketReceived;

    public event EventHandler<PortPacketTransmittedEventArgs>? PacketTransmitted;

    public event EventHandler<PortTransportFaultEventArgs>? TransportFaulted;

    /// <inheritdoc />
    public event EventHandler<PortConnectionProgressEventArgs>? ConnectionProgress;

    /// <inheritdoc />
    public long GetDroppedPacketCount(Guid portId) => _ingestPipeline.GetDroppedPacketCount(portId);

    /// <inheritdoc />
    public KissConnectionProgress? GetConnectionProgress(Guid portId) =>
        _sessionManager.GetConnectionProgress(portId);

    /// <inheritdoc />
    public long GetDroppedForwardCount(Guid portId) =>
        _digipeatRouter.GetDiscardedCandidateCount(portId);

    /// <summary>Total inbound packets dropped across all ports.</summary>
    public long TotalDroppedPackets => _ingestPipeline.TotalDroppedPackets;

    /// <summary>
    /// Persists a new port and starts it when the operator asked for it to run.
    /// </summary>
    /// <remarks>
    /// A port the operator just added is enabled by default, so a newly created
    /// port starts immediately instead of waiting for a second manual toggle.
    /// </remarks>
    public async Task AddPortAsync(PortConfig port)
    {
        ArgumentNullException.ThrowIfNull(port);

        await _configuration.AddAsync(port, CancellationToken.None).ConfigureAwait(false);

        if (port.IsEnabled)
        {
            await RequestPortPermissionsAsync(port).ConfigureAwait(false);
            _ = await _supervisor.StartPortAsync(port.Id, CancellationToken.None).ConfigureAwait(false);
        }

        await SyncKeepAliveAsync().ConfigureAwait(false);
    }

    public async Task UpdatePortAsync(PortConfig updatedPort)
    {
        ArgumentNullException.ThrowIfNull(updatedPort);

        PortConfig? stored = _configuration.Find(updatedPort.Id);
        if (stored is null)
        {
            return;
        }

        bool storedIsEnabled = stored.IsEnabled;

        // Read the supervised set before the write so the restart decision reflects
        // the session that is actually running, not the newly published intent.
        bool wasSupervised = _supervisor.FindStatus(updatedPort.Id) is { State: not PortSessionState.Stopped };

        if (!await _configuration.UpdateAsync(updatedPort, CancellationToken.None).ConfigureAwait(false))
        {
            return;
        }

        if (wasSupervised || storedIsEnabled || updatedPort.IsEnabled)
        {
            _logger.LogDebug(
                "Restarting port {PortName} ({PortId}) after settings update.",
                updatedPort.Name,
                updatedPort.Id);

            // A settings edit can move the port onto a transport that still lacks
            // its runtime permission.
            if (updatedPort.IsEnabled)
            {
                await RequestPortPermissionsAsync(updatedPort).ConfigureAwait(false);
            }

            // The running session was built from the previous settings, so it is
            // stopped before the new ones are used. The supervisor serializes this
            // against its own retries and resolves the new settings on reconnect.
            _ = await _supervisor
                .StopPortAsync(updatedPort.Id, CancellationToken.None)
                .ConfigureAwait(false);

            if (updatedPort.IsEnabled)
            {
                PortSessionStatus status = await _supervisor
                    .StartPortAsync(updatedPort.Id, CancellationToken.None)
                    .ConfigureAwait(false);

                if (status.State is PortSessionState.Degraded)
                {
                    // The edit is committed and the operator intent is preserved;
                    // the port reports degraded while supervision keeps retrying.
                    _logger.LogWarning(
                        "Port {PortName} ({PortId}) was updated but the first reconnect failed: {Error}",
                        updatedPort.Name,
                        updatedPort.Id,
                        status.Error);
                }
            }
        }

        await SyncKeepAliveAsync().ConfigureAwait(false);
    }

    public async Task RemovePortAsync(Guid id)
    {
        // Stop and forget the runtime state first, so no supervised retry outlives
        // the configuration it belonged to.
        _ = await _supervisor
            .ForgetPortAsync(id, CancellationToken.None)
            .ConfigureAwait(false);

        await _configuration.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
        await SyncKeepAliveAsync().ConfigureAwait(false);
    }

    public async Task SetPortEnabledAsync(Guid id, bool enabled)
    {
        PortConfig? current = _configuration.Find(id);
        if (current is null)
        {
            return;
        }

        if (current.IsEnabled != enabled)
        {
            // Durable-first: the store is the authority. Only after the write
            // succeeds does the published snapshot change, so a failed write can
            // never leave the runtime believing an unpersisted intent is saved.
            current = await _configuration
                .SetEnabledAsync(id, enabled, CancellationToken.None)
                .ConfigureAwait(false);

            if (current is null)
            {
                return;
            }
        }

        // Converge the runtime session to the persisted intent. This part is
        // idempotent: asking for an already-enabled port still guarantees it is
        // running, which supervision and startup both rely on.
        if (enabled)
        {
            // Permission belongs to the feature: a port the operator enables after
            // launch is asked about now, not only during the startup burst.
            await RequestPortPermissionsAsync(current).ConfigureAwait(false);

            PortSessionStatus status = await _supervisor
                .StartPortAsync(current.Id, CancellationToken.None)
                .ConfigureAwait(false);

            if (status.State is PortSessionState.Degraded)
            {
                // The saved intent stays enabled: a transient network failure must
                // never switch the operator's port off. Supervision keeps retrying
                // and the card explains what is wrong.
                _logger.LogWarning(
                    "Port {PortName} ({PortId}) was enabled but the first connect failed: {Error}",
                    current.Name,
                    current.Id,
                    status.Error);
            }
        }
        else
        {
            _ = await _supervisor
                .StopPortAsync(id, CancellationToken.None)
                .ConfigureAwait(false);
        }

        await SyncKeepAliveAsync().ConfigureAwait(false);
    }

    public Task SetPortShowOnMapAsync(Guid id, bool showOnMap) =>
        _configuration.SetShowOnMapAsync(id, showOnMap, CancellationToken.None);

    /// <summary>
    /// Asks for the runtime permissions the port needs, without letting a prompt
    /// failure block the operator's configuration change. A denied permission still
    /// surfaces through the session start and the attention banner.
    /// </summary>
    private async Task RequestPortPermissionsAsync(PortConfig port)
    {
        if (_permissionPrompter is null)
        {
            return;
        }

        try
        {
            await _permissionPrompter
                .RequestForPortAsync(port, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "Could not request runtime permissions for port {PortName} ({PortId}).",
                port.Name,
                port.Id);
        }
    }

    public async Task SendPacketAsync(Guid id, AprsPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);

        // The shared policy owns the sequence: try the running session, then only
        // an enabled port may be brought up implicitly. It re-reads enablement at
        // the moment of transmission, so a concurrent operator change wins.
        PortTransmitOutcome outcome = await _transmitPolicy
            .SendAsync(id, packet, allowImplicitStart: true, CancellationToken.None)
            .ConfigureAwait(false);

        if (outcome.Status != PortSessionSendStatus.Sent)
        {
            throw new InvalidOperationException($"Port {id} is not running.", outcome.Error);
        }

        if (outcome.StartedSession)
        {
            // Auto-starting changed the running set, so the foreground service follows.
            await SyncKeepAliveAsync().ConfigureAwait(false);
        }

        RaisePacketTransmitted(id, packet);
    }

    public async Task StopAllPortsAsync()
    {
        IReadOnlyList<PortSessionStopResult> results = await _supervisor
            .StopAllPortsAsync(CancellationToken.None)
            .ConfigureAwait(false);

        int failures = results.Count(result => result.Status == PortSessionStopStatus.Failed);
        if (failures > 0)
        {
            _logger.LogWarning(
                "{FailureCount} of {PortCount} ports reported an error while stopping.",
                failures,
                results.Count);
        }

        await SyncKeepAliveAsync().ConfigureAwait(false);
    }

    private void OnPortsChanged(object? sender, EventArgs args) => PortsChanged?.Invoke(this, EventArgs.Empty);

    private void OnSessionPacketReceived(object? sender, PortPacketReceivedEventArgs args) =>
        _ingestPipeline.Accept(args.PortId, args.Packet);

    private void OnSessionTransportFaulted(object? sender, PortTransportFaultEventArgs args) =>
        TransportFaulted?.Invoke(this, args);

    private void OnSessionConnectionProgress(object? sender, PortConnectionProgressEventArgs args) =>
        ConnectionProgress?.Invoke(this, args);

    private void OnPacketStored(object? sender, PortPacketReceivedEventArgs args)
    {
        try
        {
            PacketReceived?.Invoke(this, args);
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Exception in PacketReceived subscriber for packet from {Source}",
                args.Packet.Source);
        }

        // Forwarding runs on its own consumer: RF transmit latency must never block
        // ingest of subsequent packets from any port.
        _digipeatRouter.Enqueue(args.PortId, args.Packet);
    }

    private void OnPacketForwarded(object? sender, PortPacketTransmittedEventArgs args) =>
        RaisePacketTransmitted(args.PortId, args.Packet);

    private void RaisePacketTransmitted(Guid id, AprsPacket packet)
    {
        PacketTransmitted?.Invoke(this, new PortPacketTransmittedEventArgs(id, packet));
        _logger.LogDebug("Transmitted APRS packet on port {PortId}, Type={PacketType}.", id, packet.GetType().Name);
    }

    /// <summary>
    /// States the ports keep-alive requirement as intent. The service owns the
    /// hold: a repeated acquire is a no-op unless the hold is degraded, in which
    /// case it retries, so this type keeps no copy of the platform state.
    /// </summary>
    private async Task SyncKeepAliveAsync()
    {
        if (_sessionManager.RunningPortIds.Count > 0)
        {
            await _keepAliveService.AcquireAsync(KeepAliveReason.Ports).ConfigureAwait(false);
        }
        else
        {
            await _keepAliveService.ReleaseAsync(KeepAliveReason.Ports).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);

        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _logger.LogInformation("Disposing PortService and stopping all active ports.");

        // Detach from the producers first so no new packet enters the ingest queue
        // while it is being drained, then drain ingest before the relay so every
        // stored packet has been given to the router, then let the router discard
        // anything still pending rather than replay it later.
        _sessionManager.PacketReceived -= OnSessionPacketReceived;
        _sessionManager.TransportFaulted -= OnSessionTransportFaulted;
        _sessionManager.ConnectionProgress -= OnSessionConnectionProgress;
        _configuration.PortsChanged -= OnPortsChanged;
        _digipeatRouter.PacketForwarded -= OnPacketForwarded;

        await _ingestPipeline.DisposeAsync().ConfigureAwait(false);
        _ingestPipeline.PacketStored -= OnPacketStored;
        await _digipeatRouter.DisposeAsync().ConfigureAwait(false);

        // Stop sessions through the supervisor that owns them, bounded so a transport
        // that never answers cannot make disposal hang. A port that cannot be
        // reached is reported rather than allowed to block shutdown.
        using (CancellationTokenSource teardown = new(TimeSpan.FromSeconds(10)))
        {
            IReadOnlyList<PortSessionStopResult> stops = await _supervisor
                .StopAllPortsAsync(teardown.Token)
                .ConfigureAwait(false);
            foreach (PortSessionStopResult? failed in stops.Where(stop => stop.Status == PortSessionStopStatus.Failed))
            {
                _logger.LogWarning(
                    failed.Error,
                    "Port {PortId} did not stop cleanly during disposal.",
                    failed.PortId);
            }
        }

        // Release the port keep-alive reason on disposal. Releasing a reason that
        // is not held is a no-op, so this needs no local bookkeeping.
        await _keepAliveService.ReleaseAsync(KeepAliveReason.Ports).ConfigureAwait(false);
    }
}
