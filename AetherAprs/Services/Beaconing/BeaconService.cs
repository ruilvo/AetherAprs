// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models;
using AetherAprs.Models.Aprs;

using Geo.Abstractions.Interfaces;
using Geo.Geodesy;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherAprs.Services.Beaconing;

/// <summary>
/// Implementation of dynamic beacon service with timer-based state machine.
/// Evaluates beacon conditions periodically and on location updates.
/// </summary>
public sealed class BeaconService : IBeaconService, IAsyncDisposable
{
    private readonly ILogger<BeaconService> _logger;
    private readonly IBeaconStateStore? _stateStore;
    private readonly IGeodeticCalculator _geodeticCalculator;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _lock = new();
    private readonly ITimer _evaluationTimer;
    private readonly CancellationTokenSource _disposalCts = new();

    private DynamicBeaconMode _activeMode = DynamicBeaconMode.Walk;
    private BeaconConfig _walkConfig = BeaconConfig.CreateWalkPreset();
    private BeaconConfig _driveConfig = BeaconConfig.CreateDrivePreset();
    private BeaconConfig _customConfig = BeaconConfig.CreateCustomPreset();

    /// <summary>
    /// When the last beacon was <em>confirmed</em> on a route. A decision to transmit
    /// never advances this: only a successful send does, so a failure cannot quietly
    /// postpone the next attempt by a whole interval.
    /// </summary>
    internal DateTime LastSuccessfulTransmitTime { get; set; }

    private double? _lastCourseDegrees;
    private LocationData? _currentLocation;
    private LocationData? _previousLocation;

    /// <summary>Whether a request was raised and its send result has not arrived yet.</summary>
    private bool _awaitingTransmissionResult;

    /// <summary>Earliest instant the next attempt may be requested after a failure.</summary>
    private DateTime? _retryNotBefore;

    private bool _disposed;

    public event EventHandler<BeaconRequestedEventArgs>? BeaconRequested;

    private const int EvaluationIntervalMilliseconds = 1000; // Check every second

    public BeaconService(ILogger<BeaconService>? logger = null, TimeProvider? timeProvider = null)
        : this(stateStore: null, logger, timeProvider)
    {
    }

    public BeaconService(
        IBeaconStateStore? stateStore,
        ILogger<BeaconService>? logger,
        TimeProvider? timeProvider = null)
    {
        _stateStore = stateStore;
        _logger = logger ?? NullLogger<BeaconService>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _geodeticCalculator = new SpheroidCalculator(Spheroid.Wgs84);
        LastSuccessfulTransmitTime = UtcNow;
        TimeSpan interval = TimeSpan.FromMilliseconds(EvaluationIntervalMilliseconds);
        _evaluationTimer = _timeProvider.CreateTimer(OnEvaluationTimer, null, interval, interval);
    }

    /// <summary>The current instant from the injected clock, as a UTC instant.</summary>
    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_stateStore is null)
        {
            return;
        }

        BeaconStateSnapshot snapshot = await _stateStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            _walkConfig = snapshot.Walk;
            _driveConfig = snapshot.Drive;
            _customConfig = snapshot.Custom;
            _activeMode = snapshot.ActiveMode;
        }
    }

    public BeaconConfig CurrentConfiguration
    {
        get
        {
            lock (_lock)
            {
                return _activeMode switch
                {
                    DynamicBeaconMode.Walk => _walkConfig,
                    DynamicBeaconMode.Drive => _driveConfig,
                    DynamicBeaconMode.Custom => _customConfig,
                    _ => _walkConfig
                };
            }
        }
    }

    public IReadOnlyList<BeaconConfig> AllConfigurations
    {
        get
        {
            lock (_lock)
            {
                return [_walkConfig, _driveConfig, _customConfig];
            }
        }
    }

    public double? LastCourseDegrees
    {
        get
        {
            lock (_lock)
            {
                return _lastCourseDegrees;
            }
        }
    }

    public BeaconTransmitDecision? CurrentDecision
    {
        get
        {
            lock (_lock)
            {
                return field;
            }
        }

        private set;
    }

    public async Task SetActiveModeAsync(DynamicBeaconMode mode, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (_activeMode == mode)
            {
                return;
            }
        }

        if (_stateStore is not null)
        {
            await _stateStore.SaveActiveModeAsync(mode, cancellationToken).ConfigureAwait(false);
        }

        lock (_lock)
        {
            _logger.LogInformation("Beacon mode changed from {PreviousMode} to {NewMode}", _activeMode, mode);
            _activeMode = mode;

            // A mode switch restarts the schedule from now: the operator asked for a
            // different cadence, not for an immediate beacon under the old one.
            LastSuccessfulTransmitTime = UtcNow;
            _awaitingTransmissionResult = false;
            _retryNotBefore = null;
        }
    }

    public async Task UpdateConfigurationAsync(BeaconConfig configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ValidateMode(configuration.Mode);

        if (_stateStore is not null)
        {
            await _stateStore.SaveConfigurationAsync(configuration, cancellationToken).ConfigureAwait(false);
        }

        lock (_lock)
        {
            switch (configuration.Mode)
            {
                case DynamicBeaconMode.Walk:
                    _walkConfig = configuration;
                    break;
                case DynamicBeaconMode.Drive:
                    _driveConfig = configuration;
                    break;
                default:
                    _customConfig = configuration;
                    break;
            }
        }
    }

    private static void ValidateMode(DynamicBeaconMode mode)
    {
        if (mode is not (DynamicBeaconMode.Walk or DynamicBeaconMode.Drive or DynamicBeaconMode.Custom))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown beacon mode.");
        }
    }

    public void ProcessLocationUpdate(LocationData currentLocation)
    {
        lock (_lock)
        {
            _previousLocation = _currentLocation;
            _currentLocation = currentLocation;
        }

        // Force immediate evaluation
        EvaluateBeaconConditions();
    }

    /// <summary>Retry delay after a failed transmission attempt, in seconds.</summary>
    internal const int TransmissionRetryBackoffSeconds = 30;

    public void ReportBeaconTransmissionResult(bool success)
    {
        lock (_lock)
        {
            // The send outcome resolves the pending request either way. Only a
            // confirmed send moves the schedule forward.
            _awaitingTransmissionResult = false;

            if (success)
            {
                LastSuccessfulTransmitTime = UtcNow;
                _retryNotBefore = null;
            }
            else
            {
                // A failure leaves the last-successful instant untouched, so the
                // caller retries after a short backoff instead of a full interval.
                _retryNotBefore = UtcNow + TimeSpan.FromSeconds(TransmissionRetryBackoffSeconds);
                _logger.LogWarning(
                    "Beacon transmission failed; retry scheduled in {RetrySeconds}s",
                    TransmissionRetryBackoffSeconds);
            }
        }

        // Re-evaluate so CurrentDecision reflects the confirmed outcome without
        // waiting for the next evaluation tick.
        EvaluateBeaconConditions();
    }

    private void OnEvaluationTimer(object? state)
    {
        // Snapshot the token: the CTS is disposed after cancellation in
        // DisposeAsync, and a queued callback racing disposal must not touch it (M9).
        CancellationToken token = _disposalCts.Token;
        if (token.IsCancellationRequested || _disposed)
        {
            return;
        }

        EvaluateBeaconConditions();
    }

    private void EvaluateBeaconConditions()
    {
        BeaconRequestedEventArgs? eventArgs = null;

        lock (_lock)
        {
            // While a request is in flight, an evaluation must not raise a second
            // one: the outcome decides whether the schedule advanced or a retry is due.
            if (_awaitingTransmissionResult)
            {
                CurrentDecision = new BeaconTransmitDecision
                {
                    ShouldTransmit = false,
                    Reason = new BeaconTransmitReason.AwaitingTimeInterval(),
                    ActiveIntervalSeconds = CurrentConfigurationNoLock().SlowIntervalSeconds,
                    SecondsUntilNextBeacon = 0
                };
                return;
            }

            // After a failed attempt the retry window is honoured before the normal
            // interval is considered again.
            if (_retryNotBefore is { } retryAt && UtcNow < retryAt)
            {
                int secondsUntilRetry = Math.Max(
                    0,
                    (int)Math.Ceiling((retryAt - UtcNow).TotalSeconds));
                CurrentDecision = new BeaconTransmitDecision
                {
                    ShouldTransmit = false,
                    Reason = new BeaconTransmitReason.AwaitingTimeInterval(),
                    ActiveIntervalSeconds = CurrentConfigurationNoLock().SlowIntervalSeconds,
                    SecondsUntilNextBeacon = secondsUntilRetry
                };
                return;
            }

            if (_currentLocation == null)
            {
                // No location available yet
                CurrentDecision = new BeaconTransmitDecision
                {
                    ShouldTransmit = false,
                    Reason = new BeaconTransmitReason.NoLocationAvailable(),
                    ActiveIntervalSeconds = 0,
                    SecondsUntilNextBeacon = 0
                };
                return;
            }

            BeaconTransmitDecision decision = EvaluateLocationUpdateInternal(_currentLocation, _previousLocation);
            CurrentDecision = decision;

            _logger.LogDebug(
                "Beacon evaluate: ShouldTransmit={ShouldTransmit}, Reason={Reason}, Interval={Interval}s",
                decision.ShouldTransmit,
                decision.Reason.GetLocalizedString(),
                decision.ActiveIntervalSeconds);

            if (decision.ShouldTransmit)
            {
                // The schedule is not advanced here: it only moves once the send is
                // confirmed. Marking the request pending keeps the timer from asking
                // again while the outcome is on its way.
                _awaitingTransmissionResult = true;

                // Prepare event args to raise outside the lock
                eventArgs = new BeaconRequestedEventArgs
                {
                    Location = _currentLocation,
                    Decision = decision
                };
            }
        }

        // Raise event outside the lock to prevent deadlocks
        if (eventArgs is not null)
        {
            try
            {
                BeaconRequested?.Invoke(this, eventArgs);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in BeaconRequested event handler");
            }
        }
    }

    /// <summary>Reads the active configuration; callers already hold <see cref="_lock"/>.</summary>
    private BeaconConfig CurrentConfigurationNoLock() => _activeMode switch
    {
        DynamicBeaconMode.Walk => _walkConfig,
        DynamicBeaconMode.Drive => _driveConfig,
        DynamicBeaconMode.Custom => _customConfig,
        _ => _walkConfig
    };

    private BeaconTransmitDecision EvaluateLocationUpdateInternal(LocationData currentLocation, LocationData? previousLocation)
    {
        // The interval is measured from the last confirmed send, so a failed attempt
        // never makes the next one wait a full interval.
        TimeSpan timeSinceLastTransmit = UtcNow - LastSuccessfulTransmitTime;
        BeaconConfig config = CurrentConfigurationNoLock();

        // No previous location - can't calculate speed/course, use time-based decision
        if (previousLocation == null)
        {
            bool isTimeExpired = timeSinceLastTransmit.TotalSeconds >= config.SlowIntervalSeconds;
            return new BeaconTransmitDecision
            {
                ShouldTransmit = isTimeExpired,
                Reason = isTimeExpired
                    ? new BeaconTransmitReason.InitialOrIntervalExceeded()
                    : new BeaconTransmitReason.AwaitingTimeInterval(),
                ActiveIntervalSeconds = config.SlowIntervalSeconds,
                SecondsUntilNextBeacon = Math.Max(0, config.SlowIntervalSeconds - (int)timeSinceLastTransmit.TotalSeconds)
            };
        }

        // Use Geo package to calculate distance and bearing
        GeodeticLine? line = _geodeticCalculator.CalculateOrthodromicLine(
            previousLocation.Location,
            currentLocation.Location);

        if (line == null)
        {
            // Points are identical or calculation failed
            return new BeaconTransmitDecision
            {
                ShouldTransmit = false,
                Reason = new BeaconTransmitReason.AwaitingTimeInterval(),
                ActiveIntervalSeconds = GetActiveInterval(config, 0),
                SecondsUntilNextBeacon = (int)Math.Max(1, config.SlowIntervalSeconds - timeSinceLastTransmit.TotalSeconds)
            };
        }

        double distanceMeters = line.Distance.SiValue;
        double courseDegrees = line.Bearing12;

        // Ignore if distance is below minimum threshold (GPS jitter)
        if (distanceMeters < config.MinimumDistanceMeters)
        {
            return new BeaconTransmitDecision
            {
                ShouldTransmit = false,
                Reason = new BeaconTransmitReason.DistanceBelowMinimum
                {
                    ActualDistanceMeters = distanceMeters,
                    MinimumDistanceMeters = config.MinimumDistanceMeters
                },
                ActiveIntervalSeconds = GetActiveInterval(config, 0),
                SecondsUntilNextBeacon = (int)Math.Max(1, config.SlowIntervalSeconds - timeSinceLastTransmit.TotalSeconds)
            };
        }

        // Calculate speed (time delta in seconds from location timestamps). The
        // distance is metres, so the quotient is metres per second; the conversion
        // to the configured unit is named rather than a bare 3.6.
        double timeDelta = (currentLocation.Timestamp - previousLocation.Timestamp).TotalSeconds;
        double speedKmh = timeDelta > 0
            ? AprsUnits.MetersPerSecondToKilometersPerHour(distanceMeters / timeDelta)
            : 0;

        int courseChangeThreshold = config.CourseChangeThresholdDegrees;

        // Check if course changed significantly. Evaluation stays pure: course
        // state is only advanced below when a decision is final (M9) so that a
        // "not transmit" evaluation cannot consume/advance course state.
        if (_lastCourseDegrees.HasValue && courseChangeThreshold > 0)
        {
            double courseDelta = Math.Abs(NormalizeAngleDifference(courseDegrees - _lastCourseDegrees.Value));
            if (courseDelta >= courseChangeThreshold)
            {
                _lastCourseDegrees = courseDegrees;
                int activeInterval = GetActiveInterval(config, speedKmh);

                return new BeaconTransmitDecision
                {
                    ShouldTransmit = true,
                    Reason = new BeaconTransmitReason.CourseChanged
                    {
                        CourseDeltaDegrees = courseDelta
                    },
                    CurrentSpeedKmh = speedKmh,
                    CurrentCourseDegrees = courseDegrees,
                    ActiveIntervalSeconds = activeInterval,
                    SecondsUntilNextBeacon = activeInterval
                };
            }
        }
        else if (courseChangeThreshold <= 0)
        {
            // Course-change tracking disabled: keep reference course fresh.
            _lastCourseDegrees = courseDegrees;
        }

        // Check if time interval has expired
        int activeInterval2 = GetActiveInterval(config, speedKmh);
        bool isTimeExpired2 = timeSinceLastTransmit.TotalSeconds >= activeInterval2;

        if (isTimeExpired2)
        {
            return new BeaconTransmitDecision
            {
                ShouldTransmit = true,
                Reason = new BeaconTransmitReason.IntervalExceeded
                {
                    IntervalSeconds = activeInterval2
                },
                CurrentSpeedKmh = speedKmh,
                CurrentCourseDegrees = courseDegrees,
                ActiveIntervalSeconds = activeInterval2,
                SecondsUntilNextBeacon = activeInterval2
            };
        }

        // No beacon needed yet. Only now — after a final "not transmit" decision —
        // is it safe to seed the reference course for the next delta computation.
        _lastCourseDegrees ??= courseDegrees;
        int secondsUntilNext = Math.Max(1, activeInterval2 - (int)timeSinceLastTransmit.TotalSeconds);
        return new BeaconTransmitDecision
        {
            ShouldTransmit = false,
            Reason = new BeaconTransmitReason.WaitingForNextInterval
            {
                SecondsUntilNext = secondsUntilNext
            },
            CurrentSpeedKmh = speedKmh,
            CurrentCourseDegrees = courseDegrees,
            ActiveIntervalSeconds = activeInterval2,
            SecondsUntilNextBeacon = secondsUntilNext
        };
    }

    private static int GetActiveInterval(BeaconConfig config, double speedKmh)
    {
        if (speedKmh <= config.SlowSpeedThresholdKmh)
        {
            return config.SlowIntervalSeconds;
        }

        if (speedKmh <= config.FastSpeedThresholdKmh)
        {
            return config.NormalIntervalSeconds;
        }

        return config.FastIntervalSeconds;
    }

    private static double NormalizeAngleDifference(double angleDegrees)
    {
        while (angleDegrees > 180)
        {
            angleDegrees -= 360;
        }

        while (angleDegrees < -180)
        {
            angleDegrees += 360;
        }

        return angleDegrees;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposalCts.Cancel();

        if (_evaluationTimer is not null)
        {
            await _evaluationTimer.DisposeAsync().ConfigureAwait(false);
        }

        // Do not dispose _disposalCts: a queued timer callback may still read its
        // Token. The source is finalized with the singleton service (M9).
    }
}
