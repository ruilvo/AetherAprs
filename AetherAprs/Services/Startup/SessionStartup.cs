// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Lifecycle;
using AetherAprs.Services.Ports;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Startup;

/// <summary>
/// The last startup stage: restore the persisted session snapshot, arm the operator's
/// enabled ports and let the coordinator connect them.
/// </summary>
/// <remarks>
/// <para>
/// Arming is explicit. Ports left enabled in configuration describe what the operator
/// wants running; the coordinator only starts them when this stage arms the intent.
/// </para>
/// <para>
/// The stage depends on the supervisor contract, not on the concrete coordinator: the
/// startup sequence needs the lifecycle operations and nothing else, and the concrete
/// type carries retry tuning that startup has no business calling.
/// </para>
/// </remarks>
public sealed class SessionStartup
{
    private readonly IPortService _portService;
    private readonly IPortSessionSupervisor _supervisor;
    private readonly PortKeepAliveCoordinator _keepAliveCoordinator;
    private readonly ILogger<SessionStartup> _logger;

    /// <summary>
    /// Initializes a new session startup stage.
    /// </summary>
    /// <param name="portService">The port configuration façade.</param>
    /// <param name="supervisor">The session supervisor that owns the intent.</param>
    /// <param name="keepAliveCoordinator">
    /// The single owner of the port keep-alive hold. It is a dependency here so the
    /// hold is established before startup completes, instead of depending on an event
    /// handler that runs after the step returns.
    /// </param>
    /// <param name="telemetryBridge">
    /// The telemetry bridge. It is a constructor dependency on purpose: creating it
    /// subscribes to transport events before any session can raise one.
    /// </param>
    /// <param name="logger">The logger for the startup decision.</param>
    public SessionStartup(
        IPortService portService,
        IPortSessionSupervisor supervisor,
        PortKeepAliveCoordinator keepAliveCoordinator,
        SessionCoordinatorTelemetryBridge telemetryBridge,
        ILogger<SessionStartup> logger)
    {
        ArgumentNullException.ThrowIfNull(portService);
        ArgumentNullException.ThrowIfNull(supervisor);
        ArgumentNullException.ThrowIfNull(keepAliveCoordinator);
        ArgumentNullException.ThrowIfNull(telemetryBridge);
        ArgumentNullException.ThrowIfNull(logger);

        _portService = portService;
        _supervisor = supervisor;
        _keepAliveCoordinator = keepAliveCoordinator;
        _logger = logger;
    }

    /// <summary>
    /// Restores the persisted snapshot and arms every port the operator left enabled.
    /// </summary>
    /// <param name="cancellationToken">Cancels startup during shutdown.</param>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _supervisor.InitializeAsync(cancellationToken).ConfigureAwait(false);

        Guid[] enabledPortIds = [.. _portService.Ports
            .Where(port => port.IsEnabled)
            .Select(port => port.Id)];

        if (enabledPortIds.Length == 0)
        {
            _logger.LogInformation("No port is enabled, so the session starts disarmed.");
            await _keepAliveCoordinator.SyncAsync().ConfigureAwait(false);
            return;
        }

        _logger.LogInformation("Arming the session for {PortCount} enabled port(s).", enabledPortIds.Length);
        await _supervisor.StartAsync(enabledPortIds, cancellationToken).ConfigureAwait(false);

        // Arm the foreground-service hold before the first connect can take long: the
        // hold is what keeps Android from killing the process while the modem connects.
        await _keepAliveCoordinator.SyncAsync().ConfigureAwait(false);
    }
}
