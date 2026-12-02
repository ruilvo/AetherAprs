// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Diagnostics;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Ports;

/// <summary>
/// Bounded, single-consumer digipeat relay. See <see cref="IDigipeatRouter"/> for
/// the freshness and authorization rules.
/// </summary>
internal sealed class DigipeatRouter : IDigipeatRouter
{
    private readonly IPortConfigurationSource _configurationSource;
    private readonly IPortSessionManager _sessionManager;
    private readonly IPortTransmitPolicy _transmitPolicy;
    private readonly IDigipeaterService _digipeaterService;
    private readonly ILogger<DigipeatRouter> _logger;
    private readonly IDiagnosticEventSink? _diagnosticSink;
    private readonly TimeProvider _timeProvider;
    private readonly DigipeatDecisionLog _decisionLog;
    private readonly Channel<DigipeatCandidate> _channel;
    private readonly Lock _startLock = new();
    private Task? _consumerTask;

    // Disposed by DisposeAsync once the consumer has ended. Until then, in-flight
    // transmissions may still reference the token, and disposing it early can throw
    // ObjectDisposedException into modem threads.
    private readonly CancellationTokenSource _disposalCts = new();

    // Discards are counted per ingress port so a saturated or blocked forwarding
    // path is visible instead of silently losing candidates.
    private readonly ConcurrentDictionary<Guid, long> _discardedCandidates = new();
    private long _enqueuedCandidates;
    private long _forwardedPackets;
    private long _failedTransmissions;
    private long _totalDiscardedCandidates;
    private bool _disposed;

    public DigipeatRouter(
        IPortConfigurationSource configurationSource,
        IPortSessionManager sessionManager,
        IPortTransmitPolicy transmitPolicy,
        IDigipeaterService digipeaterService,
        ILogger<DigipeatRouter> logger,
        IDiagnosticEventSink? diagnosticSink = null,
        DigipeatRouterOptions? options = null,
        TimeProvider? timeProvider = null,
        DigipeatDecisionLog? decisionLog = null)
    {
        ArgumentNullException.ThrowIfNull(configurationSource);
        ArgumentNullException.ThrowIfNull(sessionManager);
        ArgumentNullException.ThrowIfNull(transmitPolicy);
        ArgumentNullException.ThrowIfNull(digipeaterService);
        ArgumentNullException.ThrowIfNull(logger);

        Options = Validate(options ?? DigipeatRouterOptions.Default);
        _configurationSource = configurationSource;
        _sessionManager = sessionManager;
        _transmitPolicy = transmitPolicy;
        _digipeaterService = digipeaterService;
        _logger = logger;
        _diagnosticSink = diagnosticSink;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _decisionLog = decisionLog ?? new DigipeatDecisionLog();

        // Candidates are relayed by their own consumer so a slow RF transmission
        // never holds up ingest for other ports. TryWrite never blocks,
        // so a full queue discards the incoming candidate and counts it instead of
        // silently replacing another one.
        _channel = Channel.CreateBounded<DigipeatCandidate>(new BoundedChannelOptions(Options.QueueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    public event EventHandler<PortPacketTransmittedEventArgs>? PacketForwarded;

    public DigipeatRouterOptions Options { get; }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_startLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _consumerTask ??= Task.Run(ConsumeAsync, CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    public long TotalDiscardedCandidates => Interlocked.Read(ref _totalDiscardedCandidates);

    public void Enqueue(Guid sourcePortId, AprsPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);

        if (_disposed)
        {
            return;
        }

        // Runs on the ingest consumer, so it never waits for transmit capacity.
        // The receiving session is captured now: if it is replaced before the
        // consumer dequeues this candidate, the frame is stale and is dropped
        // instead of being replayed on the new connection.
        DigipeatCandidate candidate = new(
            sourcePortId,
            packet,
            _timeProvider.GetUtcNow(),
            _sessionManager.GetSessionGeneration(sourcePortId));

        if (_channel.Writer.TryWrite(candidate))
        {
            Interlocked.Increment(ref _enqueuedCandidates);
            return;
        }

        Discard(sourcePortId, packet, DigipeatReason.QueueFull, "Digipeat queue full; candidate dropped.");
    }

    public long GetDiscardedCandidateCount(Guid sourcePortId) =>
        _discardedCandidates.TryGetValue(sourcePortId, out long count) ? count : 0;

    public IReadOnlyList<DigipeatDecisionRecord> GetRecentDecisions(int maximum = DigipeatDecisionLog.DefaultCapacity) =>
        _decisionLog.GetRecentDecisions(maximum);

    public long GetDecisionCount(DigipeatReason reason) => _decisionLog.GetCount(reason);

    public DigipeatMetrics GetMetrics() => new(
        Interlocked.Read(ref _enqueuedCandidates),
        Interlocked.Read(ref _forwardedPackets),
        Interlocked.Read(ref _totalDiscardedCandidates),
        Interlocked.Read(ref _failedTransmissions));

    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (DigipeatCandidate? candidate in _channel.Reader.ReadAllAsync(_disposalCts.Token).ConfigureAwait(false))
            {
                try
                {
                    await ForwardAsync(candidate).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_disposalCts.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    _logger.LogError(
                        exception,
                        "Failed to digipeat packet from {Source} received on port {SourcePortId}.",
                        candidate.Packet.Source,
                        candidate.SourcePortId);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during disposal.
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Digipeat queue terminated unexpectedly.");
        }
    }

    private async Task ForwardAsync(DigipeatCandidate candidate)
    {
        // Freshness is checked when the candidate is dequeued: a relay that waited
        // behind a blocked route must be discarded, never replayed.
        TimeSpan age = _timeProvider.GetUtcNow() - candidate.ReceivedAt;
        if (age > Options.MaxCandidateAge)
        {
            Discard(
                candidate.SourcePortId,
                candidate.Packet,
                DigipeatReason.CandidateExpired,
                "Digipeat candidate expired before it could be forwarded.");
            return;
        }

        IReadOnlyList<PortConfig> configuredPorts = _configurationSource.GetPorts();

        PortConfig? sourcePort = configuredPorts.FirstOrDefault(port => port.Id == candidate.SourcePortId);
        if (sourcePort is null)
        {
            Discard(
                candidate.SourcePortId,
                candidate.Packet,
                DigipeatReason.SourcePortUnknown,
                "Source port is no longer configured; forward discarded.");
            return;
        }

        // A reconnect replaces the session that heard this frame. Forwarding it now
        // would replay stale traffic on a connection it never arrived on.
        if (_sessionManager.GetSessionGeneration(candidate.SourcePortId) != candidate.SourceSessionGeneration)
        {
            Discard(
                candidate.SourcePortId,
                candidate.Packet,
                DigipeatReason.SourceSessionChanged,
                "Source session changed after the candidate was queued; forward discarded.");
            return;
        }

        // Only running sessions can carry a forward. Session ownership lives in the
        // manager, so ask it rather than inspecting state.
        List<PortInfo> availablePorts = [.. configuredPorts
            .Where(port => _sessionManager.IsRunning(port.Id))
            .Select(port => new PortInfo(
                port.Id,
                port.TypeSettings?.Type == PortType.AprsIs,
                port.IsTx,
                port.AllowDigipeat))];

        IReadOnlyList<DigipeatTarget> targets = _digipeaterService.GetDigipeatTargets(
            candidate.Packet,
            candidate.SourcePortId,
            sourcePort.TypeSettings?.Type == PortType.AprsIs,
            availablePorts);

        foreach (DigipeatTarget target in targets)
        {
            if (!_sessionManager.IsRunning(target.PortId))
            {
                // Never start a port to satisfy a forward: only operator
                // enablement may bring a port up.
                Discard(
                    candidate.SourcePortId,
                    target.Packet,
                    DigipeatReason.TargetNotRunning,
                    "Target port is not running; forward discarded.");
                continue;
            }

            await TransmitAsync(candidate, target).ConfigureAwait(false);
        }
    }

    private async Task TransmitAsync(DigipeatCandidate candidate, DigipeatTarget target)
    {
        // A wedged modem must not stall the relay consumer forever. The token is
        // linked to disposal and bounds only this transmit.
        using CancellationTokenSource transmitCts = CancellationTokenSource.CreateLinkedTokenSource(_disposalCts.Token);
        transmitCts.CancelAfter(Options.TransmitTimeout);

        try
        {
            // Digipeat transmissions go through the same shared TX policy as every
            // other producer, so transport readiness and the operator's enablement
            // are enforced once. Only the implicit-start allowance differs: a
            // forward may never bring a stopped port up.
            PortTransmitOutcome outcome = await _transmitPolicy
                .SendAsync(target.PortId, target.Packet, allowImplicitStart: false, transmitCts.Token)
                .ConfigureAwait(false);

            if (outcome.Status != PortSessionSendStatus.Sent)
            {
                Discard(
                    candidate.SourcePortId,
                    target.Packet,
                    DigipeatReason.TargetNotRunning,
                    "Target port is not running; forward discarded.");
                return;
            }

            Interlocked.Increment(ref _forwardedPackets);
            PacketForwarded?.Invoke(
                this,
                new PortPacketTransmittedEventArgs(target.PortId, target.Packet));
        }
        catch (OperationCanceledException) when (_disposalCts.IsCancellationRequested)
        {
            // Expected during disposal; the candidate is not replayed.
            throw;
        }
        catch (OperationCanceledException)
        {
            Interlocked.Increment(ref _failedTransmissions);
            _decisionLog.Record(
                _timeProvider.GetUtcNow(),
                candidate.SourcePortId,
                target.PortId,
                DigipeatReason.TransmitFailed);
            _logger.LogWarning(
                "Digipeat transmit from {Source} to port {TargetPortId} timed out after {TimeoutSeconds} seconds.",
                candidate.Packet.Source,
                target.PortId,
                Options.TransmitTimeout.TotalSeconds);
        }
        catch (Exception exception)
        {
            Interlocked.Increment(ref _failedTransmissions);
            _decisionLog.Record(
                _timeProvider.GetUtcNow(),
                candidate.SourcePortId,
                target.PortId,
                DigipeatReason.TransmitFailed);
            _diagnosticSink?.Record(
                "digipeat",
                DiagnosticSeverity.Warning,
                "Failed",
                "Digipeat transmission failed.",
                target.PortId.ToString("N"));
            _logger.LogError(
                exception,
                "Failed to digipeat packet from {Source} to port {TargetPortId}",
                candidate.Packet.Source,
                target.PortId);
        }
    }

    private void Discard(Guid sourcePortId, AprsPacket packet, DigipeatReason reason, string description)
    {
        if (_disposed)
        {
            // Shutdown is not a discard: pending candidates are dropped on purpose.
            return;
        }

        _discardedCandidates.AddOrUpdate(sourcePortId, 1, static (_, current) => current + 1);
        Interlocked.Increment(ref _totalDiscardedCandidates);
        _decisionLog.Record(_timeProvider.GetUtcNow(), sourcePortId, targetPortId: null, reason);

        _diagnosticSink?.Record(
            "digipeat",
            DiagnosticSeverity.Error,
            "Dropped",
            description,
            sourcePortId.ToString("N"));

        _logger.LogWarning(
            "Discarded digipeat candidate from {Source} received on port {SourcePortId}: {Reason}",
            packet.Source,
            sourcePortId,
            description);
    }

    private static DigipeatRouterOptions Validate(DigipeatRouterOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.QueueCapacity, 1, nameof(options.QueueCapacity));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            options.MaxCandidateAge,
            TimeSpan.Zero,
            nameof(options.MaxCandidateAge));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            options.TransmitTimeout,
            TimeSpan.Zero,
            nameof(options.TransmitTimeout));
        return options;
    }

    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);

        Task? consumer;

        lock (_startLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            consumer = _consumerTask;
        }

        _disposalCts.Cancel();
        _channel.Writer.TryComplete();

        if (consumer is null)
        {
            return;
        }

        try
        {
            await consumer.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected during disposal.
        }

        // Disposing the source is safe once the consumer has ended: the token it
        // held is no longer read, so nothing can observe ObjectDisposedException.
        _disposalCts.Dispose();
    }

    private sealed record DigipeatCandidate(
        Guid SourcePortId,
        AprsPacket Packet,
        DateTimeOffset ReceivedAt,
        long SourceSessionGeneration);
}
