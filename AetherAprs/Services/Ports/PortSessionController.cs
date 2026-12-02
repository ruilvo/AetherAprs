// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;

namespace AetherAprs.Services.Ports;

/// <summary>
/// Adapts the session manager to the coordinator's lifecycle contract.
/// </summary>
/// <remarks>
/// <para>
/// The controller resolves the port's current configuration on every connect, so a
/// settings edit is picked up by the next supervised attempt without either side
/// keeping a second copy of the port. It deliberately depends on the configuration
/// source rather than on <see cref="PortService"/>: the port service asks the
/// coordinator to run ports, and a dependency back would close a construction cycle.
/// </para>
/// <para>
/// Supervision must never rewrite persisted enablement. Starting and stopping here
/// only affect the modem session; <see cref="IPortService.SetPortEnabledAsync"/>
/// owns the durable intent.
/// </para>
/// </remarks>
public sealed class PortSessionController(
    IPortConfigurationSource configuration,
    IPortSessionManager sessionManager) : ISessionPortController
{
    public async Task ConnectAsync(Guid portId, int attempt, CancellationToken cancellationToken)
    {
        PortConfig? port = configuration.Find(portId);
        if (port is null)
        {
            // A port deleted while its supervision was still queued: the next retry
            // must fail rather than connect a port that no longer exists.
            throw new InvalidOperationException($"Port {portId} is not configured.");
        }

        PortSessionStartResult result = await sessionManager
            .StartAsync(port, attempt, cancellationToken)
            .ConfigureAwait(false);

        switch (result.Outcome)
        {
            case PortSessionStartOutcome.Started:
                return;

            case PortSessionStartOutcome.Cancelled:
                // The coordinator decides whether to retry from what it observes here,
                // so a cancelled connect must surface as cancellation instead of a
                // generic start failure.
                if (result.Error is not null)
                {
                    ExceptionDispatchInfo.Capture(result.Error).Throw();
                }

                throw new InvalidOperationException(
                    $"Port {portId} was cancelled without an exception.",
                    result.Error);

            case PortSessionStartOutcome.AlreadyRunning:
                // A refusal to do the work is not a successful connect on this
                // attempt: the caller must not report the port as live because the
                // manager declined to create a session.
                throw new InvalidOperationException(
                    $"Port {portId} could not be started: {result.Outcome}.",
                    result.Error);

            case PortSessionStartOutcome.Failed:
                throw new InvalidOperationException(
                    $"Port {portId} could not be started: {result.Outcome}.",
                    result.Error);

            default:
                throw new InvalidOperationException(
                    $"Unsupported start outcome for port {portId}: {result.Outcome}.");
        }
    }

    public bool IsLive(Guid portId) =>
        sessionManager.GetLiveness(portId) is PortSessionLiveness.Live;

    public async Task DisconnectAsync(Guid portId, CancellationToken cancellationToken) =>
        // A failed stop has already been reported by the session manager and has
        // released the port, so the coordinator only needs to know the session is
        // gone. Cancellation still propagates because the caller asked to stop waiting.
        await sessionManager
            .StopAsync(portId, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task ForgetAsync(Guid portId, CancellationToken cancellationToken) =>
        // Forgetting is the deleted-port path: the session manager discards the
        // per-port gate and generation along with the modem, so a port that no
        // longer exists cannot keep runtime state until the process exits.
        await sessionManager
            .RemoveAsync(portId, cancellationToken)
            .ConfigureAwait(false);
}
