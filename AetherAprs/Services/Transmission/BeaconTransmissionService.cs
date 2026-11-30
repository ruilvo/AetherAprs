// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Factories.Packets;
using AetherAprs.Helpers;
using AetherAprs.Localization;
using AetherAprs.Models;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Beaconing;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Ports;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Transmission;

/// <summary>
/// Service responsible for beacon transmission logic.
/// </summary>
public interface IBeaconTransmissionService : IDisposable
{
    /// <summary>
    /// Gets the last beacon decision made by the service.
    /// </summary>
    BeaconTransmitDecision? LastBeaconDecision { get; }

    /// <summary>
    /// Gets the current beacon status message.
    /// </summary>
    string BeaconStatus { get; }

    /// <summary>
    /// Event raised when beacon status changes.
    /// </summary>
    event EventHandler<string>? BeaconStatusChanged;

    /// <summary>
    /// Processes a location update through the beacon service.
    /// The service will transmit if conditions are met.
    /// </summary>
    void ProcessLocationUpdate(LocationData currentLocation);

    /// <summary>
    /// Sends a manual beacon immediately on all enabled TX ports.
    /// </summary>
    Task SendManualBeaconAsync(LocationData? userLocation);

    /// <summary>
    /// Sends an initial beacon on newly enabled ports.
    /// </summary>
    /// <returns>
    /// The ports the beacon actually left on. A port that was skipped or whose
    /// transmission failed is absent, so the caller can try it again instead of
    /// recording a beacon that never happened.
    /// </returns>
    Task<IReadOnlyCollection<Guid>> SendInitialBeaconOnPortActivationAsync(
        LocationData? userLocation,
        IEnumerable<PortConfig> portsJustEnabled);
}

/// <summary>
/// Implementation of beacon transmission service.
/// </summary>
public sealed class BeaconTransmissionService : IBeaconTransmissionService
{
    private readonly IBeaconService _beaconService;
    private readonly IOutboundBroadcast _outboundBroadcast;
    private readonly IConfigurationService _configurationService;
    private readonly IAprsPortSettingsResolver _portSettingsResolver;
    private readonly IPacketFactory _packetFactory;
    private readonly ILogger<BeaconTransmissionService> _logger;
    private readonly IBeaconTransmitQueue? _queue;
    private readonly TimeProvider _timeProvider;
    private bool _disposed;

    /// <summary>Oldest sample still worth putting on the air.</summary>
    internal static readonly TimeSpan MaximumFixAge = TimeSpan.FromMinutes(5);

    /// <summary>Worst reported horizontal accuracy still accepted for a beacon.</summary>
    internal const double MaximumAccuracyMeters = 500;

    public BeaconTransmitDecision? LastBeaconDecision { get; private set; }

    public string BeaconStatus
    {
        get;
        private set
        {
            if (field != value)
            {
                field = value;
                BeaconStatusChanged?.Invoke(this, value);
            }
        }
    } = Strings.Get("BeaconSystemReady");

    public event EventHandler<string>? BeaconStatusChanged;

    public BeaconTransmissionService(
        IBeaconService beaconService,
        IOutboundBroadcast outboundBroadcast,
        IConfigurationService configurationService,
        IAprsPortSettingsResolver portSettingsResolver,
        IPacketFactory packetFactory,
        ILogger<BeaconTransmissionService> logger,
        IBeaconTransmitQueue? queue = null,
        TimeProvider? timeProvider = null)
    {
        _beaconService = beaconService;
        _outboundBroadcast = outboundBroadcast;
        _configurationService = configurationService;
        _portSettingsResolver = portSettingsResolver;
        _packetFactory = packetFactory;
        _logger = logger;
        _queue = queue;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _beaconService.BeaconRequested += OnBeaconRequested;
    }

    /// <summary>
    /// Decides whether a fix may be beaconed. A missing fix, the 0,0 null-island
    /// placeholder, an expired sample or one reported with very poor accuracy must
    /// not be transmitted: a stale or empty position is worse than no beacon.
    /// </summary>
    /// <param name="location">The candidate fix.</param>
    /// <param name="now">The instant the decision is made, from the injected clock.</param>
    /// <param name="reason">A developer-facing explanation when the fix is rejected.</param>
    internal static bool IsUsableFix(LocationData? location, DateTimeOffset now, out string reason)
    {
        if (location is null)
        {
            reason = "no fix available";
            return false;
        }

        if (location.Location.Latitude == 0 && location.Location.Longitude == 0)
        {
            reason = "fix is the 0,0 null-island placeholder";
            return false;
        }

        if (location.Timestamp != default && now - location.Timestamp > MaximumFixAge)
        {
            reason = "fix is older than the freshness window";
            return false;
        }

        if (location.Accuracy > MaximumAccuracyMeters)
        {
            reason = "fix accuracy is worse than the accepted threshold";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    public void ProcessLocationUpdate(LocationData currentLocation)
    {
        _beaconService.ProcessLocationUpdate(currentLocation);

        BeaconTransmitDecision? decision = _beaconService.CurrentDecision;
        LastBeaconDecision = decision;

        if (decision is not null && !decision.ShouldTransmit)
        {
            BeaconStatus = Strings.Format("NextBeaconIn", decision.SecondsUntilNextBeacon, decision.Reason.GetLocalizedString());
        }
    }

    private async void OnBeaconRequested(object? sender, BeaconRequestedEventArgs e)
    {
        try
        {
            await TransmitBeaconAsync(e.Location, e.Decision).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling beacon request");
            BeaconStatus = Strings.Format("BeaconError", UserFacingFailure.Describe(ex));
            _beaconService.ReportBeaconTransmissionResult(success: false);
        }
    }

    private async Task TransmitBeaconAsync(LocationData location, BeaconTransmitDecision decision)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (!IsUsableFix(location, now, out string fixReason))
        {
            _logger.LogWarning("Beacon suppressed: {Reason}", fixReason);
            BeaconStatus = Strings.Get("BeaconPositionRejected");
            _beaconService.ReportBeaconTransmissionResult(success: false);
            return;
        }

        IReadOnlyList<PortConfig> txPorts = _outboundBroadcast.EnabledTransmitPorts();
        if (txPorts.Count == 0)
        {
            await QueueWithoutRouteAsync(location, now).ConfigureAwait(false);
            BeaconStatus = Strings.Get("NoTxPortsEnabled");
            _logger.LogWarning("Cannot transmit beacon: no TX ports enabled");
            _beaconService.ReportBeaconTransmissionResult(success: false);
            return;
        }

        string callsign = _configurationService.Current.Aprs.Callsign;
        if (string.IsNullOrEmpty(callsign))
        {
            BeaconStatus = Strings.Get("CallsignNotConfigured");
            _logger.LogWarning("Cannot transmit beacon: callsign not configured");
            _beaconService.ReportBeaconTransmissionResult(success: false);
            return;
        }

        await DrainPendingAsync(callsign, now).ConfigureAwait(false);
        PositionPacket packet = CreateBeaconPacket(location, callsign);

        int sentPortCount = 0;
        foreach (PortConfig port in txPorts)
        {
            BeaconQueueItem? queued = null;
            try
            {
                if (_queue is not null)
                {
                    BeaconEnqueueResult enqueueResult = await _queue
                        .EnqueueAsync(port.Id, location, now)
                        .ConfigureAwait(false);
                    queued = enqueueResult.Queued;
                    LogEnqueueResult(enqueueResult, port.Name);
                }

                if (queued is not null)
                {
                    await _queue!.MarkSendingAsync(queued.Id).ConfigureAwait(false);
                }

                if (!await TryTransmitAsync(packet, port, queued?.Id, now).ConfigureAwait(false))
                {
                    continue;
                }

                sentPortCount++;
                _logger.LogInformation(
                    "Beacon transmitted on port {PortName}: {Lat}, {Lon} (Speed: {Speed:F1}km/h, Course: {Course:F0}°)",
                    port.Name,
                    location.Location.Latitude,
                    location.Location.Longitude,
                    decision.CurrentSpeedKmh ?? 0,
                    decision.CurrentCourseDegrees ?? 0);
            }
            catch (Exception ex)
            {
                await MarkAttemptFailedAsync(queued?.Id, ex.Message, _timeProvider.GetUtcNow())
                    .ConfigureAwait(false);
                _logger.LogError(ex, "Error transmitting beacon on port {PortName}", port.Name);
            }
        }

        if (sentPortCount == 0)
        {
            BeaconStatus = Strings.Get("BeaconTransmissionFailed");
            _beaconService.ReportBeaconTransmissionResult(success: false);
            return;
        }

        _beaconService.ReportBeaconTransmissionResult(success: true);
        BeaconStatus = Strings.Format("BeaconSentStatus", decision.Reason.GetLocalizedString(), decision.CurrentSpeedKmh, decision.CurrentCourseDegrees);
    }

    public async Task SendManualBeaconAsync(LocationData? userLocation)
    {
        if (userLocation == null)
        {
            BeaconStatus = Strings.Get("NoLocationAvailable");
            return;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (!IsUsableFix(userLocation, now, out string fixReason))
        {
            _logger.LogWarning("Manual beacon suppressed: {Reason}", fixReason);
            BeaconStatus = Strings.Get("BeaconPositionRejected");
            return;
        }

        try
        {
            string callsign = _configurationService.Current.Aprs.Callsign;
            if (string.IsNullOrEmpty(callsign))
            {
                BeaconStatus = Strings.Get("CallsignNotConfigured");
                return;
            }

            IReadOnlyList<PortConfig> txPorts = _outboundBroadcast.EnabledTransmitPorts();
            if (txPorts.Count == 0)
            {
                await QueueWithoutRouteAsync(userLocation, now).ConfigureAwait(false);
                BeaconStatus = Strings.Get("NoTxPortsEnabled");
                return;
            }

            PositionPacket packet = CreateBeaconPacket(userLocation, callsign);

            await DrainPendingAsync(callsign, now).ConfigureAwait(false);
            int sentPortCount = 0;
            foreach (PortConfig port in txPorts)
            {
                BeaconQueueItem? queued = null;
                try
                {
                    if (_queue is not null)
                    {
                        BeaconEnqueueResult enqueueResult = await _queue
                            .EnqueueAsync(port.Id, userLocation, now)
                            .ConfigureAwait(false);
                        queued = enqueueResult.Queued;
                        LogEnqueueResult(enqueueResult, port.Name);
                    }

                    if (queued is not null)
                    {
                        await _queue!.MarkSendingAsync(queued.Id).ConfigureAwait(false);
                    }

                    if (!await TryTransmitAsync(packet, port, queued?.Id, now).ConfigureAwait(false))
                    {
                        continue;
                    }

                    sentPortCount++;
                    _logger.LogInformation("Manual beacon sent on port {PortName}", port.Name);
                }
                catch (Exception ex)
                {
                    await MarkAttemptFailedAsync(queued?.Id, ex.Message, _timeProvider.GetUtcNow())
                        .ConfigureAwait(false);
                    _logger.LogError(ex, "Error sending manual beacon on port {PortName}", port.Name);
                }
            }

            BeaconStatus = sentPortCount > 0
                ? Strings.Get("ManualBeaconSent")
                : Strings.Get("ManualBeaconTransmissionFailed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending manual beacon");
            BeaconStatus = Strings.Format("ErrorPrefix", UserFacingFailure.Describe(ex));
        }
    }

    public async Task<IReadOnlyCollection<Guid>> SendInitialBeaconOnPortActivationAsync(
        LocationData? userLocation,
        IEnumerable<PortConfig> portsJustEnabled)
    {
        ArgumentNullException.ThrowIfNull(portsJustEnabled);
        if (userLocation == null || !portsJustEnabled.Any())
        {
            return [];
        }

        if (!IsUsableFix(userLocation, _timeProvider.GetUtcNow(), out string fixReason))
        {
            _logger.LogWarning("Initial beacon suppressed: {Reason}", fixReason);
            return [];
        }

        string callsign = _configurationService.Current.Aprs.Callsign;
        if (string.IsNullOrEmpty(callsign))
        {
            return [];
        }

        PositionPacket packet = CreateBeaconPacket(userLocation, callsign);

        List<string> sentPortNames = [];
        List<Guid> sentPortIds = [];
        foreach (PortConfig port in portsJustEnabled)
        {
            try
            {
                // The activation beacon is not tracked by the outbox: it is a
                // courtesy report for a newly enabled route, so only the history row
                // matters.
                if (!await TryTransmitAsync(packet, port, queuedId: null, _timeProvider.GetUtcNow()).ConfigureAwait(false))
                {
                    continue;
                }

                sentPortNames.Add(port.Name);
                sentPortIds.Add(port.Id);
                _logger.LogInformation("Initial beacon sent due to port activation: {Port}", port.Name);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending initial beacon on port activation for {PortName}", port.Name);
            }
        }

        if (sentPortNames.Count > 0)
        {
            string portNames = string.Join(", ", sentPortNames);
            BeaconStatus = Strings.Format("InitialBeaconSentOnPortActivation", portNames);
        }

        return sentPortIds;
    }

    private PositionPacket CreateBeaconPacket(LocationData location, string callsign)
    {
        string sourceCallsign = _portSettingsResolver.GetCallsign(callsign);
        SymbolTable symbolTable = _portSettingsResolver.GetSymbolTable();
        SymbolCode symbolCode = _portSettingsResolver.GetSymbolCode();
        char? symbolOverlay = _portSettingsResolver.GetSymbolOverlay();
        double? course = _beaconService.LastCourseDegrees;
        string? comment = _beaconService.CurrentConfiguration.BeaconComment;

        return _packetFactory.CreatePositionPacket(
            location,
            sourceCallsign,
            symbolTable,
            symbolCode,
            course,
            comment,
            symbolOverlay);
    }

    private async Task DrainPendingAsync(string callsign, DateTimeOffset now)
    {
        if (_queue is null)
        {
            return;
        }

        IReadOnlyList<PortConfig> activePorts = _outboundBroadcast.EnabledTransmitPorts();

        foreach (BeaconQueueItem item in await _queue.ReconcileAsync(now).ConfigureAwait(false))
        {
            // A position captured too long ago must never be sent late: it is worse
            // than a fresh fix and would broadcast a wrong location. The outbox
            // expires it visibly on the next reconcile.
            if (now - item.CreatedUtc > MaximumFixAge)
            {
                _logger.LogWarning(
                    "Skipping stale queued beacon {BeaconId}: captured {AgeSeconds:F0}s ago.",
                    item.Id,
                    (now - item.CreatedUtc).TotalSeconds);
                continue;
            }

            PortConfig? port;
            if (item.PortId == Guid.Empty)
            {
                port = activePorts.Count > 0 ? activePorts[0] : null;
            }
            else
            {
                port = activePorts.FirstOrDefault(candidate => candidate.Id == item.PortId);
            }
            if (port is null)
            {
                continue;
            }

            LocationData location = new()
            {
                Location = new Geo.Coordinate(item.Latitude, item.Longitude),
                Altitude = item.Altitude,
                Timestamp = item.CreatedUtc
            };
            PositionPacket packet = CreateBeaconPacket(location, callsign);
            await _queue.MarkSendingAsync(item.Id).ConfigureAwait(false);
            try
            {
                if (!await TryTransmitAsync(packet, port, item.Id, now).ConfigureAwait(false))
                {
                    _logger.LogWarning("Queued beacon {BeaconId} remains pending.", item.Id);
                    continue;
                }

                _logger.LogInformation("Recovered queued beacon {BeaconId} on port {PortId}.", item.Id, port.Id);
            }
            catch (Exception exception)
            {
                await MarkAttemptFailedAsync(item.Id, exception.Message, now).ConfigureAwait(false);
                _logger.LogWarning(exception, "Queued beacon {BeaconId} remains pending.", item.Id);
            }
        }
    }

    /// <summary>
    /// Transmits the beacon on one route and keeps the beacon outbox in step with
    /// what the transmission did.
    /// </summary>
    /// <param name="packet">The beacon to transmit.</param>
    /// <param name="port">The route to use.</param>
    /// <param name="queuedId">The outbox row tracking this beacon, when there is one.</param>
    /// <param name="now">The instant the attempt is decided for.</param>
    /// <returns>True when the packet left the radio on that route.</returns>
    private async Task<bool> TryTransmitAsync(
        PositionPacket packet,
        PortConfig port,
        Guid? queuedId,
        DateTimeOffset now)
    {
        OutboundBroadcastResult broadcast = await _outboundBroadcast
            .SendAsync(packet, [port])
            .ConfigureAwait(false);
        if (!broadcast.AnySent)
        {
            await MarkAttemptFailedAsync(queuedId, DescribeFailure(broadcast), now).ConfigureAwait(false);
            return false;
        }

        if (queuedId is { } id && _queue is not null)
        {
            await _queue.MarkSentAsync(id).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Records a failed attempt without letting the record keep the beacon down.</summary>
    private async Task MarkAttemptFailedAsync(Guid? queuedId, string reason, DateTimeOffset now)
    {
        if (queuedId is not { } id || _queue is null)
        {
            return;
        }

        try
        {
            await _queue.MarkAttemptFailedAsync(id, reason, now).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Failed to record a beacon delivery failure for {BeaconId}.", id);
        }
    }

    private static string DescribeFailure(OutboundBroadcastResult result) =>
        result.Failures.Count > 0
            ? result.Failures[0].Error.Message
            : "No route accepted the beacon.";

    private async Task QueueWithoutRouteAsync(LocationData location, DateTimeOffset now)
    {
        if (_queue is null)
        {
            return;
        }

        BeaconEnqueueResult result = await _queue
            .EnqueueAsync(Guid.Empty, location, now)
            .ConfigureAwait(false);
        LogEnqueueResult(result, "any usable route");
        BeaconStatus = Strings.Get("NoTxPortsEnabled");
    }

    /// <summary>
    /// Surfaces an outbox overflow on the beacon path instead of throwing: the
    /// caller learns which beacon was evicted and whether the new one was tracked.
    /// </summary>
    private void LogEnqueueResult(BeaconEnqueueResult result, string routeDescription)
    {
        if (result.Dropped is { } dropped)
        {
            _logger.LogWarning(
                "Beacon outbox full on {Route}; dropped queued beacon {BeaconId} for port {PortId} to admit a newer beacon.",
                routeDescription,
                dropped.Id,
                dropped.PortId);
        }
        else if (result.Queued is null)
        {
            _logger.LogWarning(
                "Beacon outbox full on {Route}; the beacon was not tracked because every slot is in flight.",
                routeDescription);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _beaconService.BeaconRequested -= OnBeaconRequested;
    }
}
