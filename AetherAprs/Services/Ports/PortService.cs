// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Contracts;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Ports;

/// <summary>
/// The port façade the feature layer talks to.
/// </summary>
/// <remarks>
/// <para>
/// Configured ports belong to <see cref="IPortConfigurationService"/>, running
/// sessions to <see cref="IPortSessionSupervisor"/>, the inbound queue to
/// <see cref="IPacketIngestPipeline"/>, and the forwarding queue to
/// <see cref="IDigipeatRouter"/>. This type converges those parts for the callers
/// that need configuration changes and outbound packets together.
/// </para>
/// <para>
/// It owns no long-lived platform state. The foreground-service hold is derived from
/// the supervisor by <c>PortKeepAliveCoordinator</c>, and the telemetry counters and
/// events belong to <see cref="IRuntimePortTelemetry"/>, so a consumer never has to
/// downcast this façade to read what a port is doing.
/// </para>
/// </remarks>
public sealed class PortService : IPortService, IAsyncDisposable
{
    private readonly IPortConfigurationService _configuration;
    private readonly IPortSessionManager _sessionManager;
    private readonly IPortSessionSupervisor _supervisor;
    private readonly IPortTransmitPolicy _transmitPolicy;
    private readonly IPacketIngestPipeline _ingestPipeline;
    private readonly IDigipeatRouter _digipeatRouter;
    private readonly IRuntimePortTelemetry _telemetry;
    private readonly ILogger<PortService> _logger;
    private readonly IPortPermissionPrompter? _permissionPrompter;

    /// <summary>
    /// How long a caller waiting on the first connect attempt is held before it is
    /// answered with whatever the supervisor knows.
    /// </summary>
    /// <remarks>
    /// This bounds the caller's wait, not the attempt. A Bluetooth Classic connect
    /// can spend a minute in RFCOMM retries, and the operator's toggle must not
    /// freeze behind it. Supervision keeps working either way, and the card reports
    /// the outcome when the attempt actually ends.
    /// </remarks>
    private static readonly TimeSpan FirstAttemptWait = TimeSpan.FromSeconds(5);

    private bool _disposed;

    public PortService(
        IPortConfigurationService configuration,
        IPortSessionManager sessionManager,
        IPortSessionSupervisor supervisor,
        IPortTransmitPolicy transmitPolicy,
        IPacketIngestPipeline ingestPipeline,
        IDigipeatRouter digipeatRouter,
        IRuntimePortTelemetry telemetry,
        ILogger<PortService> logger,
        IPortPermissionPrompter? permissionPrompter = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(sessionManager);
        ArgumentNullException.ThrowIfNull(supervisor);
        ArgumentNullException.ThrowIfNull(transmitPolicy);
        ArgumentNullException.ThrowIfNull(ingestPipeline);
        ArgumentNullException.ThrowIfNull(digipeatRouter);
        ArgumentNullException.ThrowIfNull(telemetry);
        ArgumentNullException.ThrowIfNull(logger);

        _configuration = configuration;
        _sessionManager = sessionManager;
        _supervisor = supervisor;
        _transmitPolicy = transmitPolicy;
        _ingestPipeline = ingestPipeline;
        _digipeatRouter = digipeatRouter;
        _telemetry = telemetry;
        _logger = logger;
        _permissionPrompter = permissionPrompter;

        _configuration.PortsChanged += OnPortsChanged;
        _sessionManager.PacketReceived += OnSessionPacketReceived;
        _ingestPipeline.PacketStored += OnPacketStored;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default) =>
        await _configuration.InitializeAsync(cancellationToken).ConfigureAwait(false);

    public IReadOnlyList<PortConfig> Ports => _configuration.GetPorts();

    public event EventHandler? PortsChanged;

    public event EventHandler<PortPacketReceivedEventArgs>? PacketReceived;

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
            _ = await StartAndWaitForFirstAttemptAsync(port.Id).ConfigureAwait(false);
        }
    }

    public async Task UpdatePortAsync(Guid id, PortSettingsEdit settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Read the supervised set before the write so the restart decision reflects
        // the session that is actually running, not the newly published intent.
        bool wasSupervised = _supervisor.FindStatus(id) is { State: not PortSessionState.Stopped };

        PortConfig? updated = await _configuration
            .UpdateAsync(id, settings, CancellationToken.None)
            .ConfigureAwait(false);

        if (updated is null)
        {
            return;
        }

        if (!wasSupervised && !updated.IsEnabled)
        {
            // Nothing is running and nothing is meant to run: the new settings apply
            // the next time the port starts, so there is no session to converge.
            return;
        }

        _logger.LogDebug(
            "Restarting port {PortName} ({PortId}) after a settings update.",
            updated.Name,
            updated.Id);

        // A settings edit can move the port onto a transport that still lacks its
        // runtime permission.
        if (updated.IsEnabled)
        {
            await RequestPortPermissionsAsync(updated).ConfigureAwait(false);
        }

        // The running session was built from the previous settings, so it is stopped
        // before the new ones are used. The supervisor serializes this against its
        // own retries and resolves the current settings on reconnect.
        _ = await _supervisor.StopPortAsync(id, CancellationToken.None).ConfigureAwait(false);

        if (!updated.IsEnabled)
        {
            return;
        }

        PortSessionStatus status = await _supervisor
            .StartPortAsync(id, CancellationToken.None)
            .ConfigureAwait(false);

        if (status.State is PortSessionState.Degraded)
        {
            // The edit is committed and the operator intent is preserved; the port
            // reports degraded while supervision keeps retrying.
            _logger.LogWarning(
                "Port {PortName} ({PortId}) was updated but the first reconnect failed: {Error}",
                updated.Name,
                updated.Id,
                status.Error);
        }
    }

    public async Task RemovePortAsync(Guid id)
    {
        // Stop and forget the runtime state first, so no supervised retry outlives
        // the configuration it belonged to.
        _ = await _supervisor
            .ForgetPortAsync(id, CancellationToken.None)
            .ConfigureAwait(false);

        await _configuration.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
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

            PortSessionStatus status = await StartAndWaitForFirstAttemptAsync(current.Id).ConfigureAwait(false);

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
    }

    public Task SetPortShowOnMapAsync(Guid id, bool showOnMap) =>
        _configuration.SetShowOnMapAsync(id, showOnMap, CancellationToken.None);

    /// <summary>
    /// Sends a packet through the shared transmit policy.
    /// </summary>
    /// <remarks>
    /// The policy owns the sequence: use the running session, and only an enabled
    /// port may be connected implicitly. It re-reads enablement at the moment of
    /// transmission, so a concurrent operator change wins.
    /// </remarks>
    public async Task SendPacketAsync(Guid id, AprsPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);

        PortTransmitOutcome outcome = await _transmitPolicy
            .SendAsync(id, packet, allowImplicitStart: true, CancellationToken.None)
            .ConfigureAwait(false);

        if (outcome.Status != PortSessionSendStatus.Sent)
        {
            throw new InvalidOperationException($"Port {id} is not running.", outcome.Error);
        }

        _telemetry.ReportTransmitted(id, packet);
    }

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

    /// <summary>
    /// Starts a port and waits for the first attempt, but only for a bounded time.
    /// </summary>
    /// <remarks>
    /// <see cref="IPortSessionSupervisor.StartPortAsync"/> arms the port and then
    /// blocks until the first connect attempt ends. That attempt can be long — a
    /// Bluetooth Classic RFCOMM connect retries for up to a minute — and the caller
    /// here is the operator's toggle. Waiting on the whole attempt froze the page
    /// while supervision was already doing the right thing in the background, so the
    /// wait is bounded and the supervisor's current status is reported instead.
    /// </remarks>
    /// <param name="portId">Port to start.</param>
    /// <returns>
    /// The status after the attempt, or the status the supervisor currently reports
    /// when the wait expires first. Never a failure — the port stays armed.
    /// </returns>
    private async Task<PortSessionStatus> StartAndWaitForFirstAttemptAsync(Guid portId)
    {
        Task<PortSessionStatus> attempt = _supervisor.StartPortAsync(portId, CancellationToken.None);

        try
        {
            return await attempt.WaitAsync(FirstAttemptWait).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The attempt is still running under supervision. Observing it is not
            // needed for correctness, but leaving it unobserved would raise an
            // unobserved-exception fault if it fails later.
            ObserveFailure(attempt);
            return _supervisor.FindStatus(portId)
                ?? new PortSessionStatus(portId, PortSessionState.Connecting);
        }
    }

    private static void ObserveFailure(Task task) => _ = task.ContinueWith(
        static completed => _ = completed.Exception,
        CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
        TaskScheduler.Default);

    private void OnPortsChanged(object? sender, EventArgs args) => PortsChanged?.Invoke(this, EventArgs.Empty);

    private void OnSessionPacketReceived(object? sender, PortPacketReceivedEventArgs args) =>
        _ingestPipeline.Accept(args.PortId, args.Packet);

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
        // while it is being drained. The queues belong to the container, which also
        // disposes them: a façade that disposed another registration would close the
        // consumer twice and unsubscribe from a pipeline it had already torn down.
        _sessionManager.PacketReceived -= OnSessionPacketReceived;
        _configuration.PortsChanged -= OnPortsChanged;
        _ingestPipeline.PacketStored -= OnPacketStored;

        // Stop sessions through the supervisor that owns them, bounded so a transport
        // that never answers cannot make disposal hang. A port that cannot be
        // reached is reported rather than allowed to block shutdown.
        using CancellationTokenSource teardown = new(SessionCoordinator.TeardownTimeout);
        IReadOnlyList<PortSessionStopResult> stops = await _supervisor
            .StopAllPortsAsync(teardown.Token)
            .ConfigureAwait(false);

        foreach (PortSessionStopResult failed in stops)
        {
            if (failed.Status is not PortSessionStopStatus.Failed)
            {
                continue;
            }

            _logger.LogWarning(
                failed.Error,
                "Port {PortId} did not stop cleanly during disposal.",
                failed.PortId);
        }
    }
}
