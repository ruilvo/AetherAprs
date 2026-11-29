// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Lifecycle;

/// <summary>
/// Owns the <see cref="KeepAliveReason.Ports"/> hold.
/// </summary>
/// <remarks>
/// <para>
/// The hold is derived from one fact — whether the session supervisor still has an
/// armed port — instead of being acquired by whichever component happened to notice
/// a port start. Deriving it means the startup path, an operator toggle, an implicit
/// transmit start and the shutdown release all produce the same hold, and no path can
/// forget it: a cold launch with an enabled port used to run the modems with no
/// foreground-service hold at all, which let Android kill the process mid-session.
/// </para>
/// <para>
/// The reason is released exactly once, by the disposal path, so the platform state
/// and the supervisor state cannot disagree.
/// </para>
/// </remarks>
public sealed class PortKeepAliveCoordinator : IAsyncDisposable
{
    private readonly IPortSessionSupervisor _supervisor;
    private readonly IKeepAliveService _keepAliveService;
    private readonly ILogger<PortKeepAliveCoordinator> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _held;
    private bool _disposed;

    public PortKeepAliveCoordinator(
        IPortSessionSupervisor supervisor,
        IKeepAliveService keepAliveService,
        ILogger<PortKeepAliveCoordinator> logger)
    {
        ArgumentNullException.ThrowIfNull(supervisor);
        ArgumentNullException.ThrowIfNull(keepAliveService);
        ArgumentNullException.ThrowIfNull(logger);

        _supervisor = supervisor;
        _keepAliveService = keepAliveService;
        _logger = logger;

        _supervisor.StateChanged += OnSessionStateChanged;
    }

    /// <summary>
    /// Applies the current session intent to the platform hold.
    /// </summary>
    /// <remarks>
    /// A repeated call is a no-op unless the hold is degraded, in which case the
    /// platform call is retried. The keep-alive service already treats a repeated
    /// acquire that way, so no local copy of the platform state is kept here.
    /// </remarks>
    public async Task SyncAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            bool shouldHold = _supervisor.IsArmed;
            if (shouldHold)
            {
                _ = await _keepAliveService.AcquireAsync(KeepAliveReason.Ports).ConfigureAwait(false);
                _held = true;
                return;
            }

            if (!_held)
            {
                return;
            }

            _ = await _keepAliveService.ReleaseAsync(KeepAliveReason.Ports).ConfigureAwait(false);
            _held = false;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnSessionStateChanged(object? sender, SessionStateChangedEventArgs args)
    {
        // The event runs on the thread that completed the transition, which can be the
        // reconnect loop. The sync is serialized and cheap, and a failure is reported
        // rather than allowed to stop supervision.
        _ = SyncSafelyAsync();
    }

    private async Task SyncSafelyAsync()
    {
        try
        {
            await SyncAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The coordinator is being disposed; the disposal path already released
            // the hold.
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "The port keep-alive hold could not be synchronized with the session state.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _supervisor.StateChanged -= OnSessionStateChanged;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            if (!_held)
            {
                return;
            }

            _held = false;
        }
        finally
        {
            _gate.Release();
        }

        // Release outside the gate: the platform call must not be able to block a
        // caller that is racing with disposal.
        _ = await _keepAliveService.ReleaseAsync(KeepAliveReason.Ports).ConfigureAwait(false);
    }
}
