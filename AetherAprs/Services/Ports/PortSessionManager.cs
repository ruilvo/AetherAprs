// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Localization;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Modems;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Contracts;
using AetherAprs.Transports.Kiss;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Ports;

/// <summary>
/// The single owner of running modem sessions.
/// </summary>
internal sealed class PortSessionManager : IPortSessionManager
{
    /// <summary>
    /// How long a stop waits for an outstanding send before it disposes the modem
    /// anyway. A wedged transport must not block port teardown forever.
    /// </summary>
    private static readonly TimeSpan DefaultSendDrainTimeout = TimeSpan.FromSeconds(5);

    private readonly IModemFactory _modemFactory;
    private readonly IAudioDeviceLeaseRegistry _leaseRegistry;
    private readonly ILogger<PortSessionManager> _logger;

    // Guards every slot field below and the slot dictionary itself.
    private readonly Lock _stateLock = new();
    private readonly Dictionary<Guid, SessionSlot> _slots = [];
    private readonly Dictionary<Guid, IAudioDeviceLease> _deviceLeases = [];

    // Aborts transports that are still opening when the application shuts down.
    // It is deliberately not linked into stops: teardown must always run.
    private readonly CancellationTokenSource _disposalCts = new();

    // 0 = live, 1 = disposing. Claimed once so two concurrent disposals cannot both
    // run the teardown sweep or dispose the disposal token underneath a waiter.
    private int _disposeState;
    private bool _disposed;

    public PortSessionManager(
        IModemFactory modemFactory,
        IAudioDeviceLeaseRegistry leaseRegistry,
        ILogger<PortSessionManager> logger)
    {
        ArgumentNullException.ThrowIfNull(modemFactory);
        ArgumentNullException.ThrowIfNull(leaseRegistry);
        ArgumentNullException.ThrowIfNull(logger);

        _modemFactory = modemFactory;
        _leaseRegistry = leaseRegistry;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler<PortPacketReceivedEventArgs>? PacketReceived;

    /// <inheritdoc />
    public event EventHandler<PortTransportFaultEventArgs>? TransportFaulted;

    /// <inheritdoc />
    public event EventHandler<PortConnectionProgressEventArgs>? ConnectionProgress;

    /// <inheritdoc />
    public bool IsRunning(Guid portId) => GetLiveness(portId) is PortSessionLiveness.Live;

    /// <inheritdoc />
    public PortSessionLiveness GetLiveness(Guid portId)
    {
        lock (_stateLock)
        {
            if (!_slots.TryGetValue(portId, out SessionSlot? slot) || slot.Session is null)
            {
                return PortSessionLiveness.NotRunning;
            }

            // A stop keeps the session installed until its modem is torn down, so a
            // reader observes Stopping instead of guessing from a null session that
            // the port is already free to start again.
            return slot.Closing ? PortSessionLiveness.Stopping : PortSessionLiveness.Live;
        }
    }

    /// <inheritdoc />
    public long GetSessionGeneration(Guid portId)
    {
        lock (_stateLock)
        {
            return _slots.TryGetValue(portId, out SessionSlot? slot) ? slot.Generation : 0;
        }
    }

    /// <inheritdoc />
    public KissConnectionProgress? GetConnectionProgress(Guid portId)
    {
        lock (_stateLock)
        {
            return _slots.TryGetValue(portId, out SessionSlot? slot) ? slot.LastConnectionProgress : null;
        }
    }

    /// <inheritdoc />
    public ModemStatistics? GetStatistics(Guid portId)
    {
        lock (_stateLock)
        {
            // Read through to the modem instead of copying: a copy would be a second
            // source of truth for a counter only the receiver can measure.
            return _slots.TryGetValue(portId, out SessionSlot? slot) ? slot.Session?.Modem.Statistics : null;
        }
    }

    /// <inheritdoc />
    public Task<PortSessionStartResult> StartAsync(
        PortConfig port,
        CancellationToken cancellationToken = default) =>
        StartAsync(port, attempt: 1, cancellationToken);

    /// <inheritdoc />
    public async Task<PortSessionStartResult> StartAsync(
        PortConfig port,
        int attempt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);

        // The caller's token (session supervision) and disposal both abort a
        // transport that is still opening. BLE/RFCOMM connects can block for many
        // seconds, so the token must reach IKissStreamConnector.ConnectAsync.
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _disposalCts.Token);
        CancellationToken startToken = linkedCts.Token;

        SessionSlot slot = AcquireSlot(port.Id);
        bool gateHeld = false;
        try
        {
            await slot.Gate.WaitAsync(startToken).ConfigureAwait(false);
            gateHeld = true;

            lock (_stateLock)
            {
                if (slot.Session is not null)
                {
                    _logger.LogDebug("Port {PortId} ({PortName}) is already running.", port.Id, port.Name);
                    return PortSessionStartResult.AlreadyRunning(port.Id);
                }
            }

            return await StartCoreAsync(slot, port, attempt, startToken).ConfigureAwait(false);
        }
        finally
        {
            if (gateHeld)
            {
                slot.Gate.Release();
            }

            ReleaseSlot(slot);
        }
    }

    /// <inheritdoc />
    public Task<PortSessionStopResult> StopAsync(
        Guid portId,
        TimeSpan? sendDrainTimeout = null,
        CancellationToken cancellationToken = default) =>
        StopCoreAsync(portId, sendDrainTimeout ?? DefaultSendDrainTimeout, retireSlot: false, cancellationToken);

    /// <inheritdoc />
    public Task<PortSessionStopResult> RemoveAsync(Guid portId, CancellationToken cancellationToken = default) =>
        StopCoreAsync(portId, DefaultSendDrainTimeout, retireSlot: true, cancellationToken);

    /// <inheritdoc />
    public async Task<PortSessionSendStatus> SendAsync(
        Guid portId,
        AprsPacket packet,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);

        ActiveSession session;
        SessionSlot slot;
        lock (_stateLock)
        {
            if (!_slots.TryGetValue(portId, out SessionSlot? found) || found.Session is null || found.Closing)
            {
                return PortSessionSendStatus.NotRunning;
            }

            slot = found;
            session = found.Session;

            // Take the lease before leaving the lock so a stop that removed the
            // session can never dispose the modem underneath this send.
            slot.ActiveSends++;
        }

        try
        {
            await session.Modem.SendAsync(packet, cancellationToken).ConfigureAwait(false);
            return PortSessionSendStatus.Sent;
        }
        finally
        {
            CompleteSend(slot);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);

        if (Interlocked.CompareExchange(ref _disposeState, 1, 0) != 0)
        {
            return;
        }

        // Abort transports that are still opening; teardown below uses no token so
        // a shutdown can never be the reason a modem stays running.
        await _disposalCts.CancelAsync().ConfigureAwait(false);

        // Disposal releases the manager's own slots. The public restart sweep belongs
        // to the coordinator, which owns intent and reports one result per port.
        Guid[] running;
        lock (_stateLock)
        {
            running = [.. _slots.Values
                .Where(slot => slot.Session is not null)
                .Select(slot => slot.PortId)];
        }

        foreach (Guid portId in running)
        {
            try
            {
                await StopAsync(portId, sendDrainTimeout: null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Stopping port {PortId} during disposal failed before its modem could be reached.",
                    portId);
            }
        }

        SessionSlot[] slots;
        lock (_stateLock)
        {
            slots = [.. _slots.Values];
            _slots.Clear();
            _disposed = true;
        }

        foreach (SessionSlot slot in slots)
        {
            slot.Gate.Dispose();
        }

        _disposalCts.Dispose();
        _logger.LogInformation("Disposed port session manager.");
    }

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The lease is transferred to _deviceLeases for lifecycle management, or disposed in exception handlers and the finally block.")]
    private async Task<PortSessionStartResult> StartCoreAsync(
        SessionSlot slot,
        PortConfig port,
        int attempt,
        CancellationToken cancellationToken)
    {
#pragma warning disable CA2000
        IAudioDeviceLease? deviceLease = null;
#pragma warning restore CA2000
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // For AFSK ports, acquire an exclusive device lease before building the modem.
            // If the device is in use by another port, the lease is rejected and we report why.
            if (port.TypeSettings is SoundcardSettings afsk)
            {
                if (!_leaseRegistry.TryAcquire(afsk.DeviceId, port.Id, out deviceLease))
                {
                    // The device is held by another port. Name both the holder and the
                    // device in the localized sentence, so the operator learns which port
                    // is using the device instead of "audio failed" (ADR-0009).
                    IAudioDeviceLease? holder = _leaseRegistry.FindHolder(afsk.DeviceId);
                    string holderName = holder?.PortId.ToString() ?? "unknown";
                    string message = Strings.Format(
                        "DeviceInUseByPort",
                        $"{holderName} on {afsk.DeviceId.Value}");
                    var ex = new AudioDeviceUnavailableException(message, afsk.DeviceId);
                    _logger.LogWarning(
                        ex,
                        "Port {PortName} ({PortId}) cannot start: device {DeviceId} is held by another port.",
                        port.Name,
                        port.Id,
                        afsk.DeviceId);
                    return PortSessionStartResult.Failed(port.Id, ex);
                }

                lock (_stateLock)
                {
                    if (deviceLease is not null)
                    {
                        _deviceLeases[port.Id] = deviceLease;
                        deviceLease = null;  // Transfer ownership to the manager
                    }
                }
            }

            IPortModem modem = await CreateModemAsync(port, attempt, cancellationToken).ConfigureAwait(false);

            void packetHandler(object? _, AprsPacket packet) => RaisePacketReceived(port.Id, packet);
            void errorHandler(object? _, Exception exception) => RaiseTransportFault(port.Id, exception);

            modem.PacketReceived += packetHandler;
            modem.ReceiveError += errorHandler;

            try
            {
                modem.Start();
            }
            catch
            {
                // The factory created the modem's resources, so a failed start must
                // release them here instead of leaking a socket or audio capture.
                modem.PacketReceived -= packetHandler;
                modem.ReceiveError -= errorHandler;
                await modem.DisposeAsync().ConfigureAwait(false);

                // Release the device lease if it was acquired.
                if (deviceLease is not null)
                {
                    lock (_stateLock)
                    {
                        if (_deviceLeases.Remove(port.Id))
                        {
                            deviceLease.Dispose();
                            deviceLease = null;
                        }
                    }
                }

                throw;
            }

            bool installed;
            lock (_stateLock)
            {
                // Disposal snapshots the running set before it clears the slots, so a
                // session installed after that snapshot would be dropped without ever
                // being torn down: its socket, read loop and audio capture would keep
                // running for the lifetime of the process.
                installed = _disposeState == 0;
                if (installed)
                {
                    slot.Session = new ActiveSession
                    {
                        Modem = modem,
                        PacketHandler = packetHandler,
                        ReceiveErrorHandler = errorHandler
                    };

                    // A new session invalidates anything captured against the previous
                    // one: frames heard on the old connection must not be replayed here.
                    slot.Generation++;
                }
            }

            if (!installed)
            {
                // The manager began disposing while this attempt was inside the
                // transport: release the modem here rather than leaving it running.
                _logger.LogInformation(
                    "Discarding the {TransportName} modem for port {PortName} ({PortId}) because the session manager is disposing.",
                    modem.TransportName,
                    port.Name,
                    port.Id);

                await TearDownAsync(port.Id, new ActiveSession
                {
                    Modem = modem,
                    PacketHandler = packetHandler,
                    ReceiveErrorHandler = errorHandler
                }, CancellationToken.None).ConfigureAwait(false);

                // Release the device lease if it was acquired.
                if (deviceLease is not null)
                {
                    lock (_stateLock)
                    {
                        if (_deviceLeases.Remove(port.Id))
                        {
                            deviceLease.Dispose();
                            deviceLease = null;
                        }
                    }
                }

                return PortSessionStartResult.Cancelled(
                    port.Id,
                    new OperationCanceledException("The session manager is disposing."));
            }

            _logger.LogInformation(
                "Started {TransportName} modem for port {PortName} ({PortId}).",
                modem.TransportName,
                port.Name,
                port.Id);

            return PortSessionStartResult.Started(port.Id);
        }
        catch (OperationCanceledException ex) when (_disposalCts.IsCancellationRequested)
        {
            // Release the device lease if cancellation happened during disposal.
            if (deviceLease is not null)
            {
                lock (_stateLock)
                {
                    if (_deviceLeases.Remove(port.Id))
                    {
                        deviceLease.Dispose();
                    }
                }
            }

            _logger.LogDebug(
                "Start cancelled while the session manager is disposing for port {PortName} ({PortId}).",
                port.Name,
                port.Id);
            return PortSessionStartResult.Cancelled(port.Id, ex);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // Release the device lease if cancellation happened.
            if (deviceLease is not null)
            {
                lock (_stateLock)
                {
                    if (_deviceLeases.Remove(port.Id))
                    {
                        deviceLease.Dispose();
                    }
                }
            }

            // Supervision cancelled the connect (for example while stopping the
            // session); report cancellation with the token that caused it.
            _logger.LogDebug("Start cancelled for port {PortName} ({PortId}).", port.Name, port.Id);
            return PortSessionStartResult.Cancelled(port.Id, ex);
        }
        catch (Exception ex)
        {
            // Release the device lease if an unexpected error occurred.
            if (deviceLease is not null)
            {
                lock (_stateLock)
                {
                    if (_deviceLeases.Remove(port.Id))
                    {
                        deviceLease.Dispose();
                    }
                }
            }

            _logger.LogError(ex, "Failed to start modem for port {PortName} ({PortId}).", port.Name, port.Id);
            return PortSessionStartResult.Failed(port.Id, ex);
        }
        finally
        {
            // If the lease was not transferred to the manager's lease storage, dispose it here.
            // This handles paths where acquisition failed or other early returns happened.
            deviceLease?.Dispose();
        }
    }

    /// <summary>
    /// Builds the modem, converting the connector's per-stage reports into one
    /// terminal report for the port. Only a KISS port has a transport negotiation
    /// to report, so other port types stay silent instead of claiming a stage.
    /// </summary>
    private async Task<IPortModem> CreateModemAsync(
        PortConfig port,
        int attempt,
        CancellationToken cancellationToken)
    {
        if (port.TypeSettings is not KissSettings kiss)
        {
            return await _modemFactory.CreateAsync(port, cancellationToken).ConfigureAwait(false);
        }

        KissTransportKind kind = KissTransportKindResolver.FromSettings(kiss.Transport);
        KissConnectionProgressRecorder recorder = new();

        try
        {
            IPortModem modem = await _modemFactory
                .CreateAsync(port, new KissConnectionContext(recorder, attempt), cancellationToken)
                .ConfigureAwait(false);

            ReportConnectionProgress(
                port.Id,
                recorder.Latest is { Outcome: KissConnectionOutcome.Succeeded } ready
                    ? ready
                    : KissConnectionProgress.Ready(kind, attempt: attempt));

            return modem;
        }
        catch (Exception ex)
        {
            // A connector reports the stage it could not pass; the exception is only
            // the fallback for a failure that never reached the connector (a missing
            // settings object, a modem that refused to build).
            ReportConnectionProgress(
                port.Id,
                recorder.Latest switch
                {
                    { IsTerminal: true } terminal => terminal,
                    { } stage => KissConnectionProgress.Failed(
                        stage.Transport,
                        stage.Stage,
                        ex.Message,
                        attempt),
                    null => KissConnectionProgress.Failed(
                        kind,
                        KissConnectionStage.PreparingTransport,
                        ex.Message,
                        attempt)
                });

            throw;
        }
    }

    private async Task<PortSessionStopResult> StopCoreAsync(
        Guid portId,
        TimeSpan sendDrainTimeout,
        bool retireSlot,
        CancellationToken cancellationToken)
    {
        SessionSlot slot = AcquireSlot(portId);
        bool gateHeld = false;
        try
        {
            await slot.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            gateHeld = true;

            ActiveSession? session;
            Task? drained = null;
            lock (_stateLock)
            {
                session = slot.Session;

                if (session is not null)
                {
                    // Refuse new sends and remember whether any are still in flight,
                    // so the modem is not disposed while a send is inside it. The
                    // session stays installed until the finally below, so a reader
                    // observes Stopping rather than NotRunning for the whole teardown.
                    slot.Closing = true;
                    if (slot.ActiveSends > 0)
                    {
                        slot.Drained ??= new TaskCompletionSource(
                            TaskCreationOptions.RunContinuationsAsynchronously);
                        drained = slot.Drained.Task;
                    }
                }
            }

            if (session is null)
            {
                return PortSessionStopResult.NotRunning(portId);
            }

            bool drainTimedOut = false;
            Exception? error;
            try
            {
                drainTimedOut = drained is not null &&
                    !await WaitForSendsAsync(portId, drained, sendDrainTimeout, cancellationToken).ConfigureAwait(false);

                error = await TearDownAsync(portId, session, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Clearing the flag and the session here, after teardown, is what
                // makes the Stopping window observable. A transport fault may already
                // have released the session, so only this stop clears its own install.
                lock (_stateLock)
                {
                    if (ReferenceEquals(slot.Session, session))
                    {
                        slot.Session = null;
                    }

                    slot.Closing = false;
                    slot.Drained = null;

                    // Release the device lease for this port if one is held.
                    if (_deviceLeases.Remove(portId, out IAudioDeviceLease? lease))
                    {
                        lease.Dispose();
                    }
                }
            }

            return error is null
                ? PortSessionStopResult.Stopped(portId, drainTimedOut)
                : PortSessionStopResult.Failed(portId, error, drainTimedOut);
        }
        finally
        {
            if (gateHeld)
            {
                slot.Gate.Release();
            }

            ReleaseSlot(slot);

            if (retireSlot)
            {
                RetireSlot(portId);
            }
        }
    }

    /// <summary>
    /// Waits for outstanding sends to finish, bounded by the caller's deadline.
    /// Returns <see langword="false"/> when the deadline expired first.
    /// </summary>
    private async Task<bool> WaitForSendsAsync(
        Guid portId,
        Task drained,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);

        try
        {
            await drained.WaitAsync(deadline.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Port {PortId} still had a send in flight after {TimeoutSeconds} seconds; disposing its modem anyway.",
                portId,
                timeout.TotalSeconds);
            return false;
        }
    }

    /// <summary>
    /// Stops and disposes a detached session, reporting rather than throwing so the
    /// port is released from the running state no matter how the modem reacts.
    /// </summary>
    private async Task<Exception?> TearDownAsync(
        Guid portId,
        ActiveSession session,
        CancellationToken cancellationToken)
    {
        Exception? error = null;

        try
        {
            session.Modem.PacketReceived -= session.PacketHandler;
            session.Modem.ReceiveError -= session.ReceiveErrorHandler;
            await session.Modem.StopAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex;
            _logger.LogWarning(ex, "Stopping the modem for port {PortId} failed.", portId);
        }

        try
        {
            // The modem owns every resource the factory built for it, including the
            // KISS stream, so one disposal closes the whole graph.
            await session.Modem.DisposeAsync().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error ??= ex;
            _logger.LogWarning(ex, "Disposing the modem for port {PortId} failed.", portId);
        }

        if (error is null)
        {
            _logger.LogInformation("Stopped modem for port {PortId}.", portId);
        }

        return error;
    }

    private void CompleteSend(SessionSlot slot)
    {
        TaskCompletionSource? drained = null;
        lock (_stateLock)
        {
            slot.ActiveSends--;
            if (slot.Closing && slot.ActiveSends == 0)
            {
                drained = slot.Drained;
            }
        }

        drained?.TrySetResult();
    }

    private void RaisePacketReceived(Guid portId, AprsPacket packet)
    {
        try
        {
            PacketReceived?.Invoke(this, new PortPacketReceivedEventArgs { PortId = portId, Packet = packet });
        }
        catch (Exception ex)
        {
            // This runs on the modem read loop; a faulty subscriber must not stop
            // reception for the whole port.
            _logger.LogError(ex, "PacketReceived subscriber failed for port {PortId}.", portId);
        }
    }

    private void RaiseTransportFault(Guid portId, Exception exception)
    {
        lock (_stateLock)
        {
            // Release the session before anyone is told: a subscriber that asks
            // whether the port is running must observe the fault, not the transport
            // that just failed. Teardown stays with the start failure path and
            // stop, because this runs on the modem read loop and must not re-enter
            // the per-port gate.
            if (_slots.TryGetValue(portId, out SessionSlot? slot) && slot.Session is not null)
            {
                slot.Session = null;
                slot.Generation++;
            }
        }

        _logger.LogWarning(exception, "Transport fault on port {PortId}; the session was released.", portId);

        try
        {
            TransportFaulted?.Invoke(this, new PortTransportFaultEventArgs(portId, exception));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "TransportFaulted subscriber failed for port {PortId}.", portId);
        }
    }

    /// <summary>
    /// Records a connection report and publishes it, so a consumer sees the stage
    /// whether it is watching events or asking after the fact.
    /// </summary>
    private void ReportConnectionProgress(Guid portId, KissConnectionProgress progress)
    {
        lock (_stateLock)
        {
            if (_slots.TryGetValue(portId, out SessionSlot? slot))
            {
                slot.LastConnectionProgress = progress;
            }
        }

        RaiseConnectionProgress(portId, progress);
    }

    private void RaiseConnectionProgress(Guid portId, KissConnectionProgress progress)
    {
        if (progress.IsFailure)
        {
            _logger.LogWarning(
                "Port {PortId} connection stopped at {Stage} for {Transport} on attempt {Attempt}: {Failure}",
                portId,
                progress.Stage,
                progress.Transport,
                progress.Attempt,
                progress.Failure);
        }
        else
        {
            _logger.LogInformation(
                "Port {PortId} connection reached {Stage} for {Transport} on attempt {Attempt}.",
                portId,
                progress.Stage,
                progress.Transport,
                progress.Attempt);
        }

        try
        {
            ConnectionProgress?.Invoke(this, new PortConnectionProgressEventArgs(portId, progress));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ConnectionProgress subscriber failed for port {PortId}.", portId);
        }
    }

    /// <summary>
    /// Reserves the port's slot for one operation. The reservation keeps the slot
    /// alive until <see cref="ReleaseSlot"/> runs, so retirement can never dispose a
    /// gate another operation is holding.
    /// </summary>
    private SessionSlot AcquireSlot(Guid portId)
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_slots.TryGetValue(portId, out SessionSlot? slot))
            {
                slot = new SessionSlot(portId);
                _slots[portId] = slot;
            }

            slot.Users++;
            return slot;
        }
    }

    private void ReleaseSlot(SessionSlot slot)
    {
        lock (_stateLock)
        {
            slot.Users--;
            CollectIfUnusedLocked(slot);
        }
    }

    private void RetireSlot(Guid portId)
    {
        lock (_stateLock)
        {
            if (_slots.TryGetValue(portId, out SessionSlot? slot))
            {
                slot.Retired = true;
                CollectIfUnusedLocked(slot);
            }
        }
    }

    private void CollectIfUnusedLocked(SessionSlot slot)
    {
        if (!slot.Retired || slot.Users > 0 || slot.Session is not null)
        {
            return;
        }

        _slots.Remove(slot.PortId);
        slot.Gate.Dispose();
    }

    private sealed class SessionSlot(Guid portId)
    {
        public Guid PortId { get; } = portId;

        /// <summary>Serializes starts and stops for this port.</summary>
        public SemaphoreSlim Gate { get; } = new(1, 1);

        /// <summary>Operations holding this slot; guarded by the manager's lock.</summary>
        public int Users { get; set; }

        /// <summary>Set when the port was removed; guarded by the manager's lock.</summary>
        public bool Retired { get; set; }

        public ActiveSession? Session { get; set; }

        /// <summary>
        /// Number of sessions installed for this port. It only grows, so a caller can
        /// tell whether the session it observed is still the running one.
        /// </summary>
        public long Generation { get; set; }

        /// <summary>Sends currently inside the modem; guarded by the manager's lock.</summary>
        public int ActiveSends { get; set; }

        /// <summary>Set while a stop is draining; guarded by the manager's lock.</summary>
        public bool Closing { get; set; }

        /// <summary>Completes when the last outstanding send finishes; guarded by the manager's lock.</summary>
        public TaskCompletionSource? Drained { get; set; }

        /// <summary>
        /// Most recent connection report for the port; guarded by the manager's
        /// lock. Kept after the session stops so a failed connect can still be
        /// explained when the operator next opens the port.
        /// </summary>
        public KissConnectionProgress? LastConnectionProgress { get; set; }
    }

    private sealed class ActiveSession
    {
        public required IPortModem Modem { get; init; }

        public required EventHandler<AprsPacket> PacketHandler { get; init; }

        public required EventHandler<Exception> ReceiveErrorHandler { get; init; }
    }
}
