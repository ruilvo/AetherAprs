// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Diagnostics;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherAprs.Services.Ports;

public enum SessionLifecycleState
{
    // These values are persisted by SessionStateStore. They are the ones EF Core
    // already stored implicitly, pinned so a reorder can never change a saved row.
    Stopped = 0,
    Starting = 1,
    Running = 2,
    Degraded = 3,
    Stopping = 4
}

public enum PortSessionState
{
    // Persisted with the aggregate state above; see the note there.
    Stopped = 0,
    Connecting = 1,
    Connected = 2,
    Degraded = 3
}

public sealed record PortSessionStatus(
    Guid PortId,
    PortSessionState State,
    DateTimeOffset? LastReceiveUtc = null,
    DateTimeOffset? LastTransmitUtc = null,
    int RetryCount = 0,
    DateTimeOffset? NextRetryUtc = null,
    string? Error = null);

public sealed record SessionSnapshot(
    SessionLifecycleState State,
    IReadOnlyList<PortSessionStatus> Ports);

public sealed class SessionStateChangedEventArgs(SessionSnapshot snapshot) : EventArgs
{
    public SessionSnapshot Snapshot { get; } = snapshot;
}

public interface ISessionPortController
{
    /// <summary>
    /// Connects the port for one supervised attempt.
    /// </summary>
    /// <param name="portId">The port to connect.</param>
    /// <param name="attempt">
    /// One-based attempt number from the coordinator, the only retry counter. It
    /// travels to the connector so reconnect progress is reported against the same
    /// sequence the coordinator uses for backoff and status.
    /// </param>
    /// <param name="cancellationToken">Aborts a transport that is still opening.</param>
    Task ConnectAsync(Guid portId, int attempt, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the port has a live session right now.
    /// </summary>
    /// <remarks>
    /// The coordinator reads this after a connect attempt instead of assuming the
    /// return of <see cref="ConnectAsync"/> means a transport opened. The answer comes
    /// from the mechanism that owns liveness, so policy moves only on a fact.
    /// </remarks>
    bool IsLive(Guid portId);

    Task DisconnectAsync(Guid portId, CancellationToken cancellationToken);

    /// <summary>
    /// Disconnects the port and discards its per-port runtime state, for a port that
    /// is no longer configured.
    /// </summary>
    Task ForgetAsync(Guid portId, CancellationToken cancellationToken);
}

public interface ISessionStateStore
{
    Task<SessionSnapshot?> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken);
}

/// <summary>
/// Read-only projection of runtime session state, so presentation code can show what
/// a port is doing without driving supervision.
/// </summary>
/// <remarks>
/// The coordinator is the owner of session state; this interface exists only to keep
/// a view model from depending on the supervision operations as well.
/// </remarks>
public interface ISessionStatusSource
{
    /// <summary>Current runtime status of every port the coordinator has seen.</summary>
    IReadOnlyList<PortSessionStatus> Ports { get; }

    /// <summary>The aggregate lifecycle state of the supervised set.</summary>
    SessionLifecycleState State { get; }

    /// <summary>Whether any port is meant to be running.</summary>
    bool IsArmed { get; }

    /// <summary>
    /// Raised after a session transition. Subscribers must not block: the event runs
    /// on the thread that completed the transition.
    /// </summary>
    event EventHandler<SessionStateChangedEventArgs>? StateChanged;
}

/// <summary>
/// The lifecycle owner of the ports the operator asked to run.
/// </summary>
/// <remarks>
/// <para>
/// This is the only component that starts and stops modem sessions on behalf of
/// operator intent. <see cref="PortService"/> and the transmit policy ask it,
/// instead of driving <see cref="IPortSessionManager"/> themselves, so the status
/// the UI renders can never disagree with the session that is actually running.
/// </para>
/// <para>
/// Starting a port arms it for supervision: a failed first attempt leaves the port
/// degraded and the coordinator keeps retrying. Only an explicit stop disarms it.
/// That is what keeps saved enablement independent of a transient network failure.
/// </para>
/// <para>
/// A one-shot connect (<see cref="ConnectOnceAsync"/>) exists for the transmit path:
/// a producer that needs a modem for one packet must not arm a permanent reconnect
/// loop the operator never asked for.
/// </para>
/// </remarks>
public interface IPortSessionSupervisor : ISessionStatusSource
{
    /// <summary>The status of one port, or <see langword="null"/> when it was never seen.</summary>
    PortSessionStatus? FindStatus(Guid portId);

    /// <summary>
    /// Arms a port and connects it. Completes after the first attempt, whether it
    /// succeeded or not; supervision retries a failure in the background.
    /// </summary>
    Task<PortSessionStatus> StartPortAsync(Guid portId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Connects the port once without arming it for supervision.
    /// </summary>
    /// <remarks>
    /// The transmit path uses this so a single failed packet cannot leave an invisible
    /// reconnect loop retrying forever against a port the operator never enabled.
    /// </remarks>
    /// <returns>The status after the attempt, degraded with the failure message.</returns>
    Task<PortSessionStatus> ConnectOnceAsync(Guid portId, CancellationToken cancellationToken = default);

    /// <summary>Disarms a port, cancels its retries and disconnects it.</summary>
    Task<PortSessionStopResult> StopPortAsync(Guid portId, CancellationToken cancellationToken = default);

    /// <summary>Stops a port and forgets its runtime status, for a deleted port.</summary>
    Task<PortSessionStopResult> ForgetPortAsync(Guid portId, CancellationToken cancellationToken = default);

    /// <summary>Disarms and disconnects every supervised port.</summary>
    Task<IReadOnlyList<PortSessionStopResult>> StopAllPortsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores the persisted session snapshot. Idempotent: a second call is a no-op.
    /// </summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Arms the given ports and starts supervising them. And disarm-able intent is
    /// what distinguishes a saved enablement from a running session.
    /// </summary>
    Task StartAsync(IReadOnlyCollection<Guid> portIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordinates application lifecycle and reconnect work independently of the UI.
/// </summary>
/// <remarks>
/// <para>
/// The coordinator keeps the operator's intent (<see cref="Intent"/>) apart from
/// the runtime status of each port. Intent is never persisted, so a restarted
/// process comes up disarmed. Runtime transitions are written through a single
/// coalescing writer, and diagnostic timestamps are flushed on a fixed interval
/// instead of once per packet. Stopping always uses an internal deadline: a
/// cancelled caller cannot leave sessions half torn down.
/// </para>
/// <para>
/// The supervision token is created here and never linked to a caller's token. A
/// caller's token only bounds that caller's own wait, so a cancelled startup or
/// shutdown can never poison the token every later supervision attempt depends on.
/// </para>
/// </remarks>
public sealed class SessionCoordinator : IAsyncDisposable, IPortSessionSupervisor
{
    /// <summary>
    /// The one deadline shared by session teardown and the port service that drives
    /// it, so a wedged transport is bounded identically on every stop path.
    /// </summary>
    internal static readonly TimeSpan TeardownTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan DefaultInitialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultMaximumBackoff = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DefaultDiagnosticPersistInterval = TimeSpan.FromMinutes(1);

    private readonly ISessionPortController _portController;
    private readonly ISessionStateStore _stateStore;
    private readonly SessionStateWriter _stateWriter;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<double> _jitter;
    private readonly TimeSpan _initialBackoff;
    private readonly TimeSpan _maximumBackoff;
    private readonly TimeSpan _teardownTimeout;
    private readonly TimeSpan _diagnosticPersistInterval;
    private readonly IDiagnosticEventSink? _diagnostics;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, PortSessionStatus> _ports = [];

    // Per-port supervision lifetime. This is not a gate: the manager's slot gate
    // serializes connect attempts. The handle only lets stop and dispose cancel and
    // await the retry loop that policy owns.
    private readonly Dictionary<Guid, PortLoop> _loops = [];

    private CancellationTokenSource? _sessionCts;
    private SessionIntent _intent = SessionIntent.Disarmed;
    private ITimer? _diagnosticTimer;
    private SessionLifecycleState _state = SessionLifecycleState.Stopped;
    private bool _initialized;
    private bool _disposed;

    public SessionCoordinator(
        ISessionPortController portController,
        ISessionStateStore stateStore,
        TimeProvider? timeProvider = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        Func<double>? jitter = null,
        TimeSpan? initialBackoff = null,
        TimeSpan? maximumBackoff = null,
        IDiagnosticEventSink? diagnostics = null,
        ILogger<SessionCoordinator>? logger = null,
        TimeSpan? teardownTimeout = null,
        TimeSpan? diagnosticPersistInterval = null)
    {
        ArgumentNullException.ThrowIfNull(portController);
        ArgumentNullException.ThrowIfNull(stateStore);

        _portController = portController;
        _stateStore = stateStore;
        _stateWriter = new SessionStateWriter(
            stateStore,
            logger ?? NullLogger<SessionCoordinator>.Instance);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _delayAsync = delayAsync ?? Task.Delay;
        _jitter = jitter ?? (() => Random.Shared.NextDouble());
        _initialBackoff = initialBackoff ?? DefaultInitialBackoff;
        _maximumBackoff = maximumBackoff ?? DefaultMaximumBackoff;
        _teardownTimeout = teardownTimeout ?? TeardownTimeout;
        _diagnosticPersistInterval = diagnosticPersistInterval ?? DefaultDiagnosticPersistInterval;
        _diagnostics = diagnostics;

        if (_initialBackoff <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(initialBackoff));
        }

        if (_maximumBackoff < _initialBackoff)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumBackoff));
        }

        if (_teardownTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(teardownTimeout));
        }

        if (_diagnosticPersistInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(diagnosticPersistInterval));
        }
    }

    public SessionLifecycleState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>
    /// The operator's desired running set. Disarmed until an explicit start.
    /// </summary>
    public SessionIntent Intent
    {
        get
        {
            lock (_gate)
            {
                return _intent;
            }
        }
    }

    /// <inheritdoc />
    public bool IsArmed
    {
        get
        {
            lock (_gate)
            {
                return _intent.IsArmed;
            }
        }
    }

    public event EventHandler<SessionStateChangedEventArgs>? StateChanged;

    public IReadOnlyList<PortSessionStatus> Ports
    {
        get
        {
            lock (_gate)
            {
                return [.. _ports.Values];
            }
        }
    }

    /// <inheritdoc />
    public PortSessionStatus? FindStatus(Guid portId)
    {
        lock (_gate)
        {
            return _ports.TryGetValue(portId, out PortSessionStatus? status) ? status : null;
        }
    }

    /// <summary>
    /// Restores the persisted snapshot and begins persisting transitions.
    /// </summary>
    /// <remarks>
    /// Initialization is idempotent: a second call is a no-op. Re-running it would
    /// discard the runtime status of every supervised port and then persist that
    /// empty snapshot, turning a harmless duplicate startup step into data loss.
    /// </remarks>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        lock (_gate)
        {
            if (_initialized)
            {
                return;
            }
        }

        SessionSnapshot? snapshot = await _stateStore.LoadAsync(cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            if (_initialized)
            {
                return;
            }

            _ports.Clear();
            if (snapshot is not null)
            {
                foreach (PortSessionStatus port in snapshot.Ports)
                {
                    _ports[port.PortId] = port with
                    {
                        State = PortSessionState.Stopped,
                        NextRetryUtc = null
                    };
                }
            }

            _intent = SessionIntent.Disarmed;
            _state = SessionLifecycleState.Stopped;
            _initialized = true;
        }

        // Persistence begins with the first real transition, not when the container
        // happened to build the coordinator.
        _stateWriter.Start();
        StartDiagnosticTimer();
    }

    /// <summary>
    /// Arms every port in the set and starts supervising them.
    /// </summary>
    /// <remarks>
    /// This is the startup path: it returns as soon as the reconnect work is
    /// scheduled, so a slow transport never delays the rest of the application.
    /// </remarks>
    public Task StartAsync(
        IReadOnlyCollection<Guid> portIds,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(portIds);
        if (portIds.Count == 0)
        {
            throw new ArgumentException("At least one port is required.", nameof(portIds));
        }

        return ArmAsync(portIds, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PortSessionStatus> StartPortAsync(
        Guid portId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        TaskCompletionSource<PortSessionStatus> firstAttempt = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        bool supervised;
        lock (_gate)
        {
            if (!_initialized)
            {
                throw new InvalidOperationException("Session coordinator is not initialized.");
            }

            if (_state is SessionLifecycleState.Stopping)
            {
                throw new InvalidOperationException("The session is stopping.");
            }

            _intent = SessionIntent.Armed([.. _intent.PortIds, portId]);
            supervised = TryStartReconnectLoopLocked(portId, firstAttempt);
        }

        PublishTransition();

        if (!supervised)
        {
            // Another caller is already supervising this port; its retries are what
            // the operator will see, so report the state that exists now.
            return FindStatus(portId)
                ?? new PortSessionStatus(portId, PortSessionState.Connecting);
        }

        // The caller's token bounds only this wait. It is deliberately not linked
        // into the supervision token: a cancelled startup must not stop the port the
        // operator asked to run, and must not poison every later attempt.
        return await firstAttempt.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<PortSessionStatus> ConnectOnceAsync(
        Guid portId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        if (FindStatus(portId) is { State: PortSessionState.Connected } connected)
        {
            return connected;
        }

        _ = TryApplyPortTransition(portId, PortSessionTrigger.Connect);

        try
        {
            await _portController.ConnectAsync(portId, attempt: 1, cancellationToken).ConfigureAwait(false);

            if (!_portController.IsLive(portId))
            {
                return FailOneShot(
                    portId,
                    $"Port {portId} did not stay live after a one-shot connect.");
            }

            _ = TryApplyPortTransition(portId, PortSessionTrigger.Connected);

            // The observation is now in _ports; return it instead of a synthesised
            // status, so FindStatus and the caller can never disagree.
            return FindStatus(portId)
                ?? throw new InvalidOperationException(
                    $"Port {portId} lost its status after a one-shot connect.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // A one-shot connect never arms supervision, so a failure is reported and
            // forgotten: the operator's saved enablement is what decides whether the
            // port comes up again.
            _diagnostics?.Record(
                "session",
                DiagnosticSeverity.Warning,
                "ConnectOnce",
                $"A one-shot port connect failed: {exception.Message}");
            return FailOneShot(portId, exception.Message);
        }
    }

    /// <summary>
    /// Records a one-shot connect that produced no live session, so the caller and
    /// <see cref="FindStatus"/> carry the same degraded fact.
    /// </summary>
    private PortSessionStatus FailOneShot(Guid portId, string error)
    {
        _ = TryApplyPortTransition(
            portId,
            PortSessionTrigger.Faulted,
            status => status with { Error = error });

        return FindStatus(portId)
            ?? new PortSessionStatus(portId, PortSessionState.Degraded, Error: error);
    }

    /// <inheritdoc />
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The supervision was removed from the map, and it disposes its own token source when its loop ends; the coordinator only signals it.")]
    public async Task<PortSessionStopResult> StopPortAsync(
        Guid portId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        PortLoop? loop;
        lock (_gate)
        {
            _intent = SessionIntent.Armed(_intent.PortIds.Where(id => id != portId));
            _loops.Remove(portId, out loop);
        }

        // The loop owns its token source and disposes it when its run ends, so
        // cancelling here can never reach a disposed source.
        loop?.Cancel();

        using CancellationTokenSource teardown = new(_teardownTimeout);
        PortSessionStopResult result = await StopOneAsync(
            portId,
            loop?.Completion,
            teardown.Token).ConfigureAwait(false);

        PublishTransition();

        return result;
    }

    /// <inheritdoc />
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The supervision was removed from the map, and it disposes its own token source when its loop ends; the coordinator only awaits it.")]
    public async Task<PortSessionStopResult> ForgetPortAsync(
        Guid portId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        PortLoop? loop;
        lock (_gate)
        {
            _intent = SessionIntent.Armed(_intent.PortIds.Where(id => id != portId));
            _loops.Remove(portId, out loop);
        }

        loop?.Cancel();

        using CancellationTokenSource teardown = new(_teardownTimeout);
        if (loop is not null)
        {
            try
            {
                await loop.Completion.WaitAsync(teardown.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _diagnostics?.Record(
                    "session",
                    DiagnosticSeverity.Warning,
                    "Forgetting",
                    "The teardown deadline expired while waiting for a reconnect attempt.");
            }
            catch (Exception)
            {
                // The loop already recorded the failure on the port status.
            }
        }

        PortSessionStopResult result;

        try
        {
            // The controller discards the per-port runtime state, so a deleted port
            // does not keep a gate and a status row until the process exits.
            await _portController.ForgetAsync(portId, teardown.Token).ConfigureAwait(false);
            result = PortSessionStopResult.Stopped(portId);
        }
        catch (OperationCanceledException) when (teardown.IsCancellationRequested)
        {
            result = PortSessionStopResult.Failed(
                portId,
                new TimeoutException("The teardown deadline expired while forgetting a port."));
        }
        catch (Exception exception)
        {
            _diagnostics?.Record(
                "session",
                DiagnosticSeverity.Error,
                "Forgetting",
                $"A port could not be forgotten: {exception.Message}");
            result = PortSessionStopResult.Failed(portId, exception);
        }

        bool changed;
        lock (_gate)
        {
            changed = _ports.Remove(portId);
            UpdateAggregateStateLocked();
        }

        if (changed)
        {
            PublishTransition();
        }

        return result;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PortSessionStopResult>> StopAllPortsAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return StopCoreAsync();
    }

    /// <summary>
    /// Adds ports to the intent and schedules their supervision without waiting for
    /// the first attempt.
    /// </summary>
    private Task ArmAsync(IEnumerable<Guid> portIds, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_initialized)
            {
                throw new InvalidOperationException("Session coordinator is not initialized.");
            }

            if (_state is SessionLifecycleState.Stopping)
            {
                return Task.CompletedTask;
            }

            _intent = SessionIntent.Armed([.. _intent.PortIds, .. portIds]);
            _sessionCts ??= new CancellationTokenSource();

            foreach (Guid portId in _intent.PortIds)
            {
                _ = TryStartReconnectLoopLocked(portId, firstAttempt: null);
            }
        }

        PublishTransition();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Creates the supervision loop for one port when it is not already running.
    /// The caller must hold <see cref="_gate"/>.
    /// </summary>
    /// <returns><see langword="true"/> when a new loop was started.</returns>
    private bool TryStartReconnectLoopLocked(
        Guid portId,
        TaskCompletionSource<PortSessionStatus>? firstAttempt)
    {
        if (_state is SessionLifecycleState.Stopping)
        {
            return false;
        }

        // The parent source is created on the first arm rather than by a separate
        // startup call, so a port the operator enables before the bulk start still
        // gets supervised instead of being reported as connecting forever.
        _sessionCts ??= new CancellationTokenSource();
        CancellationToken parentToken = _sessionCts.Token;

        if (_loops.TryGetValue(portId, out PortLoop? running) && !running.Completion.IsCompleted)
        {
            return false;
        }

        PortSessionState current = _ports.TryGetValue(portId, out PortSessionStatus? known)
            ? known.State
            : PortSessionState.Stopped;
        PortSessionState connecting = PortSession.TryFire(
            current,
            PortSessionTrigger.Connect,
            out PortSessionState next,
            ReportIgnoredTransition)
            ? next
            : current;

        _ports[portId] = (known ?? new PortSessionStatus(portId, connecting)) with
        {
            State = connecting,
            RetryCount = 0,
            NextRetryUtc = null,
            Error = null
        };

        // The port is armed and connecting, so the aggregate must say so even before
        // the first attempt reports back: a slow BLE connect otherwise leaves the
        // whole session reading Stopped while a modem is being opened.
        UpdateAggregateStateLocked();

        PortLoop loop = new(parentToken);
        _loops[portId] = loop;
        loop.Start(cancellationToken => ReconnectLoopAsync(portId, firstAttempt, cancellationToken));
        return true;
    }

    /// <summary>
    /// Stops every session and disarms the intent.
    /// </summary>
    /// <remarks>
    /// Stopping is not cancellable by the caller: teardown runs against an internal
    /// deadline so a shutdown that has already cancelled its own token still releases
    /// the transports.
    /// </remarks>
    public async Task StopAsync()
    {
        ThrowIfDisposed();
        _ = await StopCoreAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Completes once the current session snapshot reached the state store.
    /// </summary>
    public Task FlushAsync(CancellationToken cancellationToken = default) =>
        _stateWriter.FlushAsync(cancellationToken);

    public Task ReportReceiveAsync(Guid portId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplyObservation(
            portId,
            status => status with { LastReceiveUtc = _timeProvider.GetUtcNow() });
        return Task.CompletedTask;
    }

    public Task ReportTransmitAsync(Guid portId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplyObservation(
            portId,
            status => status with { LastTransmitUtc = _timeProvider.GetUtcNow() });
        return Task.CompletedTask;
    }

    public Task ReportPortFaultAsync(
        Guid portId,
        Exception exception,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exception);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryApplyPortTransition(
            portId,
            PortSessionTrigger.Faulted,
            status => status with
            {
                Error = exception.Message,
                NextRetryUtc = _timeProvider.GetUtcNow()
            }))
        {
            // A late transport callback from a modem that was already torn down must
            // not resurrect a degraded lifecycle state or a reconnect loop after the
            // operator stopped the session. The transition table names the refused
            // event in diagnostics, so nothing is retried or logged twice here.
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            if (_sessionCts is null ||
                _state is SessionLifecycleState.Stopping or SessionLifecycleState.Stopped ||
                (_loops.TryGetValue(portId, out PortLoop? loop) && !loop.Completion.IsCompleted))
            {
                return Task.CompletedTask;
            }

            _ = TryStartReconnectLoopLocked(portId, firstAttempt: null);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Disarms every port, cancels supervision and disconnects the transports.
    /// </summary>
    /// <remarks>
    /// Teardown always runs against an internal deadline so a wedged transport
    /// cannot keep the session alive after the operator asked to stop. Every port
    /// is reported, including the ones whose disconnect failed.
    /// </remarks>
    private async Task<IReadOnlyList<PortSessionStopResult>> StopCoreAsync()
    {
        Guid[] ports;
        Task[] loops;

        lock (_gate)
        {
            if (_state is SessionLifecycleState.Stopped
                && _loops.Count == 0
                && _ports.Count == 0)
            {
                return [];
            }

            _intent = SessionIntent.Disarmed;
            _state = SessionLifecycleState.Stopping;
            ports = [.. _ports.Keys];
            loops = [.. _loops.Values.Select(loop => loop.Completion)];
            _loops.Clear();
            _sessionCts?.Cancel();
        }

        using CancellationTokenSource teardown = new(_teardownTimeout);

        try
        {
            await Task.WhenAll(loops).WaitAsync(teardown.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the normal exit path for the reconnect loops. A
            // deadline expiry surfaces through the disconnect sweep below.
        }
        catch (Exception exception)
        {
            _diagnostics?.Record(
                "session",
                DiagnosticSeverity.Error,
                "Stopping",
                $"A reconnect loop ended with an error: {exception.Message}");
        }

        List<PortSessionStopResult> results = [with(ports.Length)];
        foreach (Guid portId in ports)
        {
            results.Add(await StopOneAsync(portId, loop: null, teardown.Token).ConfigureAwait(false));
        }

        lock (_gate)
        {
            // The supervision loops have completed and disposed their own sources, so
            // the parent source can be released here without a waiter inside a delay.
            _sessionCts?.Dispose();
            _sessionCts = null;
            _state = SessionLifecycleState.Stopped;
        }

        PublishTransition();

        try
        {
            await _stateWriter.FlushAsync(teardown.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _diagnostics?.Record(
                "session",
                DiagnosticSeverity.Warning,
                "Stopping",
                "The teardown deadline expired before the final session state was written.");
        }

        return results;
    }

    /// <summary>
    /// Waits for one port's supervision to end, disconnects it, and records it as
    /// stopped. Never throws: a port that fails to disconnect is still released.
    /// </summary>
    private async Task<PortSessionStopResult> StopOneAsync(
        Guid portId,
        Task? loop,
        CancellationToken teardownToken)
    {
        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(teardownToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (teardownToken.IsCancellationRequested)
            {
                _diagnostics?.Record(
                    "session",
                    DiagnosticSeverity.Warning,
                    "Stopping",
                    "The teardown deadline expired while waiting for a reconnect attempt.");
            }
            catch (Exception)
            {
                // The loop already recorded the failure on the port status.
            }
        }

        Exception? error = null;
        try
        {
            await _portController.DisconnectAsync(portId, teardownToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (teardownToken.IsCancellationRequested)
        {
            _diagnostics?.Record(
                "session",
                DiagnosticSeverity.Warning,
                "Stopping",
                "The teardown deadline expired while disconnecting a port.");
        }
        catch (Exception exception)
        {
            error = exception;
            _diagnostics?.Record(
                "session",
                DiagnosticSeverity.Error,
                "Stopping",
                $"A port could not be disconnected: {exception.Message}");
        }

        lock (_gate)
        {
            if (_ports.TryGetValue(portId, out PortSessionStatus? current))
            {
                _ = PortSession.TryFire(
                    current.State,
                    PortSessionTrigger.Disconnect,
                    out PortSessionState stopped,
                    ReportIgnoredTransition);

                _ports[portId] = current with
                {
                    State = stopped,
                    RetryCount = 0,
                    NextRetryUtc = null,
                    Error = null
                };
            }

            UpdateAggregateStateLocked();
        }

        return error is null
            ? PortSessionStopResult.Stopped(portId)
            : PortSessionStopResult.Failed(portId, error);
    }

    private async Task ReconnectLoopAsync(
        Guid portId,
        TaskCompletionSource<PortSessionStatus>? firstAttempt,
        CancellationToken cancellationToken)
    {
        int retryCount = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            _ = TryApplyPortTransition(
                portId,
                PortSessionTrigger.Connect,
                status => status with
                {
                    RetryCount = retryCount,
                    NextRetryUtc = null,
                    Error = null
                });

            try
            {
                await _portController
                    .ConnectAsync(portId, retryCount + 1, cancellationToken)
                    .ConfigureAwait(false);

                if (!_portController.IsLive(portId))
                {
                    // A connect that returns without a live session is a fault, not a
                    // success: the mechanism owns the fact, the return value does not.
                    throw new InvalidOperationException(
                        $"Port {portId} returned from connect without a live session.");
                }

                _ = TryApplyPortTransition(
                    portId,
                    PortSessionTrigger.Connected,
                    status => status with
                    {
                        RetryCount = 0,
                        NextRetryUtc = null,
                        Error = null
                    });
                ReportFirstAttempt(portId, firstAttempt);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                ReportFirstAttempt(portId, firstAttempt);
                return;
            }
            catch (Exception ex)
            {
                retryCount++;
                TimeSpan delay = CalculateBackoff(retryCount);
                _ = TryApplyPortTransition(
                    portId,
                    PortSessionTrigger.Faulted,
                    status => status with
                    {
                        RetryCount = retryCount,
                        NextRetryUtc = now.Add(delay),
                        Error = ex.Message
                    });

                // Only the caller that asked for this start needs the first outcome;
                // later attempts are supervision.
                ReportFirstAttempt(portId, firstAttempt);
                firstAttempt = null;

                try
                {
                    await _delayAsync(delay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        ReportFirstAttempt(portId, firstAttempt);
    }

    /// <summary>
    /// Publishes the outcome of the first supervised attempt to the caller that
    /// asked for the start, if it is still waiting.
    /// </summary>
    private void ReportFirstAttempt(Guid portId, TaskCompletionSource<PortSessionStatus>? firstAttempt)
    {
        if (firstAttempt is null)
        {
            return;
        }

        firstAttempt.TrySetResult(
            FindStatus(portId) ?? new PortSessionStatus(portId, PortSessionState.Stopped));
    }

    private TimeSpan CalculateBackoff(int retryCount)
    {
        double exponentialSeconds = Math.Min(
            _maximumBackoff.TotalSeconds,
            _initialBackoff.TotalSeconds * Math.Pow(2, retryCount - 1));
        double jitterFactor = 0.5 + Math.Clamp(_jitter(), 0, 1) * 0.5;
        return TimeSpan.FromSeconds(Math.Min(
            _maximumBackoff.TotalSeconds,
            exponentialSeconds * jitterFactor));
    }

    /// <summary>
    /// Records a diagnostic observation for a port the coordinator supervises.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Telemetry is read-only input: the coordinator only updates a port it already
    /// owns. A port that is not part of the supervised set — an implicit one-shot
    /// transmit, a deleted port — must not gain a status row from a packet arriving
    /// on it, or the persisted snapshot would grow rows nobody supervises.
    /// </para>
    /// <para>
    /// An observation carries a timestamp, never a state: the port's transition table
    /// is the only writer of <see cref="PortSessionStatus.State"/>, so a late
    /// telemetry callback cannot resurrect a session that teardown already stopped.
    /// Nothing is published here for the same reason — receive and transmit timestamps
    /// are diagnostics, and rewriting the whole session file, raising
    /// <see cref="StateChanged"/> and recording a diagnostic for every received packet
    /// saturates the disk on a busy APRS-IS feed. They travel with the next transition
    /// or the periodic flush.
    /// </para>
    /// </remarks>
    private void ApplyObservation(
        Guid portId,
        Func<PortSessionStatus, PortSessionStatus> update)
    {
        lock (_gate)
        {
            if (!_ports.TryGetValue(portId, out PortSessionStatus? current))
            {
                return;
            }

            _ports[portId] = update(current) with { State = current.State };
        }
    }

    /// <summary>
    /// Applies a session event to one port, keeping the other fields as they are.
    /// </summary>
    /// <param name="portId">The port whose session changed.</param>
    /// <param name="trigger">The event being recorded.</param>
    /// <param name="update">Additional fields to set alongside the new state.</param>
    /// <returns>
    /// <see langword="false"/> when the event is not legal from the port's current
    /// state, which means the transition already happened elsewhere: a transport
    /// fault arriving after teardown stopped the session must not resurrect it.
    /// </returns>
    private bool TryApplyPortTransition(
        Guid portId,
        PortSessionTrigger trigger,
        Func<PortSessionStatus, PortSessionStatus>? update = null)
    {
        bool changed;
        lock (_gate)
        {
            if (!_ports.TryGetValue(portId, out PortSessionStatus? current))
            {
                current = new PortSessionStatus(portId, PortSessionState.Stopped);
            }

            if (!PortSession.TryFire(
                current.State,
                trigger,
                out PortSessionState next,
                ReportIgnoredTransition))
            {
                return false;
            }

            PortSessionStatus updated = current with { State = next };
            if (update is not null)
            {
                updated = update(updated);
            }

            _ports[portId] = updated;

            SessionLifecycleState previousAggregateState = _state;
            UpdateAggregateStateLocked();

            // A per-port transition matters to the UI even when the aggregate does
            // not move (two ports starting, one becoming connected).
            changed = next != current.State || _state != previousAggregateState;
        }

        if (changed)
        {
            PublishTransition();
        }

        return true;
    }

    private void UpdateAggregateStateLocked()
    {
        if (_state is SessionLifecycleState.Stopping)
        {
            return;
        }

        // Aggregate over the ports that are meant to run. A port the operator
        // stopped is not "starting": asking about it kept the whole session stuck
        // in Starting forever, which is exactly what the card rendered.
        List<PortSessionStatus> active = [];
        foreach (PortSessionStatus port in _ports.Values)
        {
            if (port.State is not PortSessionState.Stopped)
            {
                active.Add(port);
            }
        }

        if (active.Count == 0)
        {
            _state = SessionLifecycleState.Stopped;
        }
        else if (active.Any(port => port.State is PortSessionState.Degraded))
        {
            _state = SessionLifecycleState.Degraded;
        }
        else if (active.All(port => port.State == PortSessionState.Connected))
        {
            _state = SessionLifecycleState.Running;
        }
        else
        {
            _state = SessionLifecycleState.Starting;
        }
    }

    private void PublishTransition()
    {
        SessionSnapshot snapshot;
        lock (_gate)
        {
            snapshot = new SessionSnapshot(_state, [.. _ports.Values]);
        }

        _stateWriter.Request(snapshot);

        try
        {
            StateChanged?.Invoke(this, new SessionStateChangedEventArgs(snapshot));
        }
        catch (Exception ex)
        {
            // Observers must not interrupt persistence or reconnect work, but a
            // subscriber that fails silently leaves the port cards stale forever with
            // nothing in the log to explain it.
            _diagnostics?.Record(
                "session",
                DiagnosticSeverity.Error,
                "StateChangedSubscriberFailed",
                $"A session state observer failed: {ex.GetType().Name}.");
        }

        _diagnostics?.Record(
            "session",
            SeverityFor(snapshot.State),
            snapshot.State.ToString(),
            "Session state changed.");
    }

    private void StartDiagnosticTimer()
    {
        if (_diagnosticPersistInterval <= TimeSpan.Zero)
        {
            return;
        }

        _diagnosticTimer?.Dispose();
        _diagnosticTimer = _timeProvider.CreateTimer(
            OnDiagnosticTick,
            null,
            _diagnosticPersistInterval,
            _diagnosticPersistInterval);
    }

    private void OnDiagnosticTick(object? state)
    {
        if (Volatile.Read(ref _disposed))
        {
            return;
        }

        SessionSnapshot snapshot;
        lock (_gate)
        {
            if (!_initialized)
            {
                return;
            }

            snapshot = new SessionSnapshot(_state, [.. _ports.Values]);
        }

        // The latest receive and transmit timestamps are worth one small write per
        // interval even when the lifecycle state did not change.
        _stateWriter.Request(snapshot);
    }

    private static DiagnosticSeverity SeverityFor(SessionLifecycleState state) =>
        state switch
        {
            SessionLifecycleState.Degraded => DiagnosticSeverity.Warning,
            _ => DiagnosticSeverity.Information
        };

    /// <summary>
    /// Reports a session event the port's state machine refused, so a late transport
    /// callback is visible in diagnostics instead of being dropped. This is an
    /// expected race, not a failure: teardown may stop a session while a fault is
    /// already on its way, and the table is what keeps the fault from resurrecting it.
    /// </summary>
    private void ReportIgnoredTransition(PortSessionState state, PortSessionTrigger trigger) =>
        _diagnostics?.Record(
            "session",
            DiagnosticSeverity.Information,
            "IgnoredTransition",
            $"A {trigger} event arrived for a port that was already {state}.");

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopCoreAsync().ConfigureAwait(false);

        _disposed = true;
        _diagnosticTimer?.Dispose();
        _diagnosticTimer = null;
        await _stateWriter.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// One port's retry loop together with the token source it runs on.
    /// </summary>
    /// <remarks>
    /// This handle owns cancellation and completion; it is not a gate. The session
    /// manager's per-slot gate is the only serialization point for connect attempts.
    /// The source is disposed only once the loop has ended, and every cancellation is
    /// serialized against that disposal: disposing it from the stop path instead left
    /// a pending delay holding a token whose source was already gone.
    /// </remarks>
    private sealed class PortLoop : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        private readonly Lock _lock = new();
        private bool _disposed;

        public PortLoop(CancellationToken parentToken)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
        }

        public Task Completion { get; private set; } = Task.CompletedTask;

        public void Start(Func<CancellationToken, Task> loop)
        {
            Completion = RunAsync(loop);
        }

        public void Cancel()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _cts.Cancel();
            }
        }

        private async Task RunAsync(Func<CancellationToken, Task> loop)
        {
            try
            {
                await loop(_cts.Token).ConfigureAwait(false);
            }
            finally
            {
                Dispose();
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _cts.Dispose();
            }
        }
    }
}
