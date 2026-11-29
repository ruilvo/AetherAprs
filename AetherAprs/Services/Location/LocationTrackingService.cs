// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models;
using AetherAprs.Services.Platform;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Location;

/// <summary>
/// What asking the platform to deliver fixes produced.
/// </summary>
public enum LocationTrackingStart
{
    /// <summary>The worker started and fixes will arrive.</summary>
    Started,

    /// <summary>The worker was already running, so nothing changed.</summary>
    AlreadyRunning,

    /// <summary>Location services are absent or disabled on this device.</summary>
    Unavailable,

    /// <summary>The operator refused the location permission.</summary>
    Denied
}

/// <summary>
/// Service responsible for GPS location tracking.
/// </summary>
public interface ILocationTrackingService : IDisposable
{
    /// <summary>
    /// Gets the current location, or null if not available.
    /// </summary>
    LocationData? CurrentLocation { get; }

    /// <summary>
    /// Gets whether location tracking is currently active.
    /// </summary>
    bool IsTracking { get; }

    /// <summary>
    /// Gets whether location services are available on the device.
    /// </summary>
    bool IsLocationAvailable { get; }

    /// <summary>
    /// Event raised when location is updated.
    /// </summary>
    event EventHandler<LocationData>? LocationUpdated;

    /// <summary>
    /// Starts periodic location tracking.
    /// Assumes location permission has already been granted.
    /// </summary>
    /// <returns>What the attempt produced, so the caller does not have to guess.</returns>
    Task<LocationTrackingStart> StartTrackingAsync();

    /// <summary>
    /// Requests location permission and starts tracking if granted.
    /// Use this method when permission status is unknown.
    /// </summary>
    /// <returns>What the attempt produced, so the caller does not have to guess.</returns>
    Task<LocationTrackingStart> RequestPermissionAndStartTrackingAsync();

    /// <summary>
    /// Stops location tracking.
    /// </summary>
    void StopTracking();
}

/// <summary>
/// Implementation of location tracking service.
/// </summary>
public sealed class LocationTrackingService(
    ILocationService locationService,
    IKeepAliveService keepAliveService,
    ILogger<LocationTrackingService> logger,
    IPermissionService? permissionService = null,
    IPermissionAttentionReporter? permissionAttention = null) : ILocationTrackingService
{
    private const int PollingIntervalSeconds = 5;
    private const int ErrorRetryIntervalSeconds = 10;

    private readonly ILocationService _locationService = locationService;
    private readonly IKeepAliveService _keepAliveService = keepAliveService;
    private readonly ILogger<LocationTrackingService> _logger = logger;
    private readonly IPermissionService? _permissionService = permissionService;
    private readonly IPermissionAttentionReporter? _permissionAttention = permissionAttention;
    private readonly Lock _stateLock = new();
    private CancellationTokenSource? _locationUpdateCancellation;
    private Task? _updateLoopTask;
    private bool _disposed;

    public LocationData? CurrentLocation { get; private set; }
    public bool IsTracking { get; private set; }
    public bool IsLocationAvailable => _locationService.IsLocationAvailable();

    public event EventHandler<LocationData>? LocationUpdated;

    public async Task<LocationTrackingStart> StartTrackingAsync()
    {
        Task? staleLoop;
        CancellationTokenSource? staleCancellation;

        lock (_stateLock)
        {
            if (_disposed)
            {
                return LocationTrackingStart.Unavailable;
            }

            if (IsTracking)
            {
                _logger.LogWarning("Location tracking already started");
                return LocationTrackingStart.AlreadyRunning;
            }

            if (!_locationService.IsLocationAvailable())
            {
                // Reporting this as a start would leave every consumer waiting for a
                // fix that is never sampled.
                _logger.LogWarning("Location services are not available");
                return LocationTrackingStart.Unavailable;
            }

            // Capture the previous loop and CTS so they can be retired outside
            // the lock without racing the new loop's lifecycle (H3).
            staleLoop = _updateLoopTask;
            staleCancellation = _locationUpdateCancellation;

            _locationUpdateCancellation = new CancellationTokenSource();
            _updateLoopTask = RunLocationUpdateLoopAsync(_locationUpdateCancellation.Token);
            IsTracking = true;
        }

        // Keep the app alive (foreground service + wake lock on Android) while
        // tracking is active, so GPS polling continues in the background.
        await _keepAliveService.AcquireAsync(KeepAliveReason.LocationTracking).ConfigureAwait(false);

        // Give the old loop a moment to observe cancellation, then dispose its
        // CTS. The old loop must never see a disposed CTS while awaiting.
        if (staleCancellation is not null)
        {
            staleCancellation.Cancel();
            _ = Task.Run(async () =>
            {
                if (staleLoop is not null)
                {
                    try
                    {
                        await staleLoop.ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Stale location update loop ended with an error");
                    }
                }

                staleCancellation.Dispose();
            });
        }

        _logger.LogInformation("Location tracking started");

        return LocationTrackingStart.Started;
    }

    public async Task<LocationTrackingStart> RequestPermissionAndStartTrackingAsync()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return LocationTrackingStart.Unavailable;
            }

            if (IsTracking)
            {
                _logger.LogWarning("Location tracking already started");
                return LocationTrackingStart.AlreadyRunning;
            }
        }

        PermissionRequestResult locationPermission = await RequestLocationPermissionAsync().ConfigureAwait(false);
        if (!locationPermission.IsGranted)
        {
            _logger.LogWarning(
                "Location permission {Outcome}; tracking does not start",
                locationPermission.Outcome);
            return LocationTrackingStart.Denied;
        }

        // Battery exemption belongs to this feature: tracking is the only reason the
        // application needs to keep running in the background. Asking here keeps the
        // prompt out of startup for users who never enable tracking.
        if (_permissionService is not null)
        {
            try
            {
                PermissionRequestResult exemption = await _permissionService
                    .RequestAsync(PermissionKind.BatteryOptimization)
                    .ConfigureAwait(false);

                if (exemption.RequiresApplicationSettings)
                {
                    _logger.LogWarning(
                        "The battery optimization exemption is permanently denied; location updates may be deferred until the operator grants it in the application settings");
                }
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Could not request the battery optimization exemption");
            }
        }

        return await StartTrackingAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Requests the location permission through the adapter the attention banner
    /// already understands, so a permanent denial is reported with the recovery
    /// action it allows. Hosts without that adapter fall back to the location
    /// service's own dialog.
    /// </summary>
    private async Task<PermissionRequestResult> RequestLocationPermissionAsync()
    {
        if (_permissionService is null)
        {
            bool granted = await _locationService.RequestLocationPermissionAsync().ConfigureAwait(false);
            PermissionRequestResult fallback = granted
                ? PermissionRequestResult.Granted(PermissionKind.Location)
                : PermissionRequestResult.Denied(PermissionKind.Location);

            // The dialog cannot distinguish a permanent denial, but the outcome still
            // belongs in the same attention record the adapter path reports to.
            _permissionAttention?.Report(fallback);
            return fallback;
        }

        PermissionRequestResult result = await _permissionService
            .RequestAsync(PermissionKind.Location)
            .ConfigureAwait(false);

        _permissionAttention?.Report(result);
        return result;
    }

    public void StopTracking()
    {
        CancellationTokenSource? cancellation;
        Task? loopTask;

        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            cancellation = _locationUpdateCancellation;
            loopTask = _updateLoopTask;
            _locationUpdateCancellation = null;
            _updateLoopTask = null;
            IsTracking = false;
        }

        // Cancel outside the lock; the loop disposes its own CTS on exit so we
        // never dispose a CTS that a pending Task.Delay is still using (H3).
        cancellation?.Cancel();
        _ = RetireLoopAsync(cancellation, loopTask);

        // Release the location-tracking keep-alive reason.
        _ = ReleaseKeepAliveAsync();
    }

    private async Task RunLocationUpdateLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    LocationData location = await _locationService.GetCurrentLocationAsync(cancellationToken).ConfigureAwait(false);

                    CurrentLocation = location;
                    LocationUpdated?.Invoke(this, location);

                    _logger.LogDebug("Location update applied.");

                    await Task.Delay(TimeSpan.FromSeconds(PollingIntervalSeconds), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    // Raced with disposal of a stale CTS that was already replaced;
                    // treat it as cancellation (H3).
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error getting location");

                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(ErrorRetryIntervalSeconds), cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when tracking stops.
        }
    }

    private async Task RetireLoopAsync(CancellationTokenSource? cancellation, Task? loopTask)
    {
        if (loopTask is not null)
        {
            try
            {
                await loopTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Location update loop ended with an error");
            }
        }

        cancellation?.Dispose();
    }

    private async Task ReleaseKeepAliveAsync()
    {
        try
        {
            await _keepAliveService.ReleaseAsync(KeepAliveReason.LocationTracking).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to release location-tracking keep-alive");
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cancellation;
        Task? loopTask;

        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            cancellation = _locationUpdateCancellation;
            loopTask = _updateLoopTask;
            _locationUpdateCancellation = null;
            _updateLoopTask = null;
            IsTracking = false;
        }

        cancellation?.Cancel();
        _ = RetireLoopAsync(cancellation, loopTask);
        _ = ReleaseKeepAliveAsync();
    }
}
