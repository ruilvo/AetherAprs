// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Factories.ViewModels;
using AetherAprs.Localization;
using AetherAprs.Models;
using AetherAprs.Services.Location;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Services.Transmission;
using AetherAprs.Services.UI;
using AetherAprs.ViewModels.Components;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Mapsui.Layers;

using Microsoft.Extensions.Logging;

namespace AetherAprs.ViewModels.Pages;

/// <summary>
/// Main home page ViewModel that coordinates location tracking, beacon transmission, and map display.
/// </summary>
public partial class HomeViewModel : ViewModelBase, IDisposable
{
    private readonly ILocationCoordinator _locationCoordinator;
    private readonly IBeaconTransmissionService _beaconTransmissionService;
    private readonly IUserLocationLayerService _userLocationLayerService;
    private readonly IReceivedBeaconsMapLayerService _receivedBeaconsLayerService;
    private readonly IMapTileSourceService _mapTileSourceService;
    private readonly IPortService _portService;
    private readonly IPacketDetailsViewModelFactory _packetDetailsFactory;
    private readonly IObjectDetailsViewModelFactory _objectDetailsFactory;
    private readonly INavigationService _navigationService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IPermissionAttentionReporter _permissionAttention;
    private readonly IPermissionService _permissionService;
    private readonly ILogger<HomeViewModel> _logger;
    private readonly HashSet<Guid> _initialBeaconSentPorts = [];
    private readonly SemaphoreSlim _initialBeaconLock = new(1, 1);
    private readonly SemaphoreSlim _beaconPurposeGate = new(1, 1);
    private bool _disposed;
    private bool _hasReceivedFirstLocation;
    private bool _isTrackingRequested;
    private bool _beaconPurposeHeld;

    [ObservableProperty]
    public partial MapViewModel Map { get; set; }

    [ObservableProperty]
    public partial bool IsDynamicBeaconingEnabled { get; set; } = true;

    [ObservableProperty]
    public partial string BeaconStatus { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether a permission currently keeps part
    /// of the application from working.
    /// </summary>
    [ObservableProperty]
    public partial bool HasPermissionWarning { get; set; }

    /// <summary>
    /// Gets or sets the localized explanation of what is blocked and what the
    /// operator can do about it.
    /// </summary>
    [ObservableProperty]
    public partial string PermissionWarningText { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether only the application settings can
    /// grant the blocked permission again.
    /// </summary>
    [ObservableProperty]
    public partial bool CanOpenPermissionSettings { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the map is not drawing the tile source
    /// the operator configured.
    /// </summary>
    [ObservableProperty]
    public partial bool HasMapSourceWarning { get; set; }

    /// <summary>
    /// Gets or sets the localized explanation of which tile source the map is actually
    /// using and why the configured one was rejected.
    /// </summary>
    [ObservableProperty]
    public partial string MapSourceWarningText { get; set; } = string.Empty;

    /// <summary>
    /// Map layers owned by the injected layer services. The Home view reads
    /// these to register them on the MapControl without touching the DI container.
    /// </summary>
    public ILayer UserLocationLayer => _userLocationLayerService.Layer;
    public ILayer BeaconTrailsLayer => _receivedBeaconsLayerService.TrailsLayer;
    public ILayer BeaconsLayer => _receivedBeaconsLayerService.BeaconsLayer;
    public ILayer BaseMapLayer { get; }

    public HomeViewModel(
        ILocationCoordinator locationCoordinator,
        IBeaconTransmissionService beaconTransmissionService,
        IUserLocationLayerService userLocationLayerService,
        IReceivedBeaconsMapLayerService receivedBeaconsLayerService,
        IMapTileSourceService mapTileSourceService,
        IPortService portService,
        MapViewModel mapViewModel,
        IPacketDetailsViewModelFactory packetDetailsFactory,
        IObjectDetailsViewModelFactory objectDetailsFactory,
        INavigationService navigationService,
        IUiDispatcher uiDispatcher,
        IPermissionAttentionReporter permissionAttention,
        IPermissionService permissionService,
        ILogger<HomeViewModel> logger)
    {
        _locationCoordinator = locationCoordinator;
        _beaconTransmissionService = beaconTransmissionService;
        _userLocationLayerService = userLocationLayerService;
        _receivedBeaconsLayerService = receivedBeaconsLayerService;
        _mapTileSourceService = mapTileSourceService;
        _portService = portService;
        _packetDetailsFactory = packetDetailsFactory;
        _objectDetailsFactory = objectDetailsFactory;
        _navigationService = navigationService;
        _uiDispatcher = uiDispatcher;
        _permissionAttention = permissionAttention;
        _permissionService = permissionService;
        _logger = logger;
        Map = mapViewModel;
        BaseMapLayer = _mapTileSourceService.CreateBaseMapLayer();

        // A configured offline package that could not be opened is worth a visible
        // notice: otherwise the map silently shows online tiles the operator did not
        // ask for and is told nothing when the connection drops.
        MapTileSourceStatus baseMapStatus = _mapTileSourceService.Status;
        HasMapSourceWarning = baseMapStatus.IsFallback;
        MapSourceWarningText = baseMapStatus.IsFallback
            ? DescribeMapSourceFallback(baseMapStatus)
            : string.Empty;

        // Subscribe to events
        _portService.PortsChanged += OnPortsChanged;
        _locationCoordinator.LocationChanged += OnLocationUpdated;
        _beaconTransmissionService.BeaconStatusChanged += OnBeaconStatusChanged;
        _permissionAttention.Changed += OnPermissionAttentionChanged;

        // Initialize beacon status
        BeaconStatus = _beaconTransmissionService.BeaconStatus;
        RefreshPermissionWarning();
    }

    private void OnBeaconStatusChanged(object? sender, string status) =>
        // Events arrive on background threads; observable properties must update on the UI thread.
        _uiDispatcher.Post(() => BeaconStatus = status);

    private void OnPermissionAttentionChanged(object? sender, EventArgs e) =>
        _uiDispatcher.Post(RefreshPermissionWarning);

    /// <summary>
    /// Rebuilds the permission banner from the outcomes that still need the
    /// operator. A granted or unavailable permission leaves nothing to act on, so
    /// only denials reach the banner.
    /// </summary>
    private void RefreshPermissionWarning()
    {
        IReadOnlyList<PermissionAttention> outstanding = _permissionAttention.Outstanding;
        if (outstanding.Count == 0)
        {
            HasPermissionWarning = false;
            CanOpenPermissionSettings = false;
            PermissionWarningText = string.Empty;
            return;
        }

        string names = string.Join(", ", outstanding.Select(attention => PermissionName(attention.Kind)));
        bool requiresSettings = outstanding.Any(attention => attention.RequiresApplicationSettings);
        bool limitsBackgroundTracking = outstanding.Any(attention =>
            attention.Kind == PermissionKind.BackgroundLocation);

        HasPermissionWarning = true;

        // Background location can only be changed in the application settings, and a
        // refusal limits tracking rather than breaking it, so it gets its own wording
        // instead of the generic denial sentence.
        CanOpenPermissionSettings = requiresSettings || limitsBackgroundTracking;
        PermissionWarningText = Strings.Format(
            limitsBackgroundTracking
                ? "PermissionWarningBackgroundLocation"
                : requiresSettings
                    ? "PermissionWarningPermanentlyDenied"
                    : "PermissionWarningDenied",
            names);
    }

    /// <summary>
    /// Explains which tile source the map fell back to and why.
    /// </summary>
    private static string DescribeMapSourceFallback(MapTileSourceStatus status) => status.FallbackReason switch
    {
        MapTileSourceFallbackReason.NotConfigured => Strings.Get("MapSourceFallbackNotConfigured"),
        MapTileSourceFallbackReason.FileMissing => Strings.Format(
            "MapSourceFallbackMissing",
            status.Detail ?? string.Empty),
        MapTileSourceFallbackReason.PackageCorrupt => Strings.Format(
            "MapSourceFallbackCorrupt",
            status.Detail ?? string.Empty),
        _ => string.Empty
    };

    private static string PermissionName(PermissionKind kind) => kind switch
    {
        PermissionKind.Notifications => Strings.Get("PermissionKindNotifications"),
        PermissionKind.Bluetooth => Strings.Get("PermissionKindBluetooth"),
        PermissionKind.Location => Strings.Get("Location"),
        PermissionKind.BackgroundLocation => Strings.Get("PermissionKindBackgroundLocation"),
        PermissionKind.Audio => Strings.Get("PermissionKindAudio"),
        PermissionKind.BatteryOptimization => Strings.Get("PermissionKindBatteryOptimization"),
        _ => kind.ToString()
    };

    [RelayCommand]
    private async Task OpenPermissionSettingsAsync()
    {
        if (!CanOpenPermissionSettings)
        {
            return;
        }

        try
        {
            if (!await _permissionService.OpenApplicationSettingsAsync().ConfigureAwait(false))
            {
                _logger.LogWarning("The platform did not open the application settings");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Opening the application settings failed");
        }
    }

    private void OnLocationUpdated(object? sender, LocationSnapshot snapshot) =>
        // The coordinator delivers fixes from the tracking worker's thread; marshal
        // all map/UI mutation onto the UI thread.
        _uiDispatcher.Post(() =>
        {
            try
            {
                LocationData currentLocation = snapshot.Location;

                // Update map with new location
                _userLocationLayerService.UpdateLocation(currentLocation);

                // Auto-center on first location received
                bool firstLocation = !_hasReceivedFirstLocation;
                if (firstLocation)
                {
                    Map.CenterOnUser();
                    _hasReceivedFirstLocation = true;
                }
                // If follow mode is enabled, continuously center and rotate map
                else if (Map.IsFollowModeEnabled)
                {
                    Map.CenterOnUser();
                }

                // Evaluate beacon transmission if enabled
                if (IsDynamicBeaconingEnabled)
                {
                    _beaconTransmissionService.ProcessLocationUpdate(currentLocation);
                }

                // The activation beacon is a one-off per route, sent once a position
                // exists. Repeating it on every poll would retry a route that is down
                // every five seconds; a port enabled later is covered by PortsChanged.
                if (firstLocation)
                {
                    _ = ReconcileInitialBeaconsAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing location update");
            }
        });

    private async void OnPortsChanged(object? sender, EventArgs e)
    {
        try
        {
            await ReconcileInitialBeaconsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending initial beacon on port activation");
        }
    }

    private async Task ReconcileInitialBeaconsAsync()
    {
        LocationData? location = _locationCoordinator.Current?.Location;
        if (location is null)
        {
            return;
        }

        // Everything below runs under the wait, including the wait itself: a fault in
        // the lock or in the settings read must not escape into the posted location
        // update, where nothing observes the task.
        try
        {
            await _initialBeaconLock.WaitAsync().ConfigureAwait(false);
            try
            {
                IReadOnlyList<PortConfig> ports = _portService.Ports;
                _initialBeaconSentPorts.RemoveWhere(portId =>
                    !ports.Any(port => port.Id == portId && port.IsEnabled && port.IsTx));

                List<PortConfig> portsToBeacon = [.. ports.Where(port => port.IsEnabled && port.IsTx && !_initialBeaconSentPorts.Contains(port.Id))];

                if (portsToBeacon.Count == 0)
                {
                    return;
                }

                IReadOnlyCollection<Guid> beaconed = await _beaconTransmissionService
                    .SendInitialBeaconOnPortActivationAsync(location, portsToBeacon)
                    .ConfigureAwait(false);

                // Only a port the beacon actually left on counts as done; a route that
                // refused it is tried again the next time the port set changes.
                foreach (Guid portId in beaconed)
                {
                    _initialBeaconSentPorts.Add(portId);
                }
            }
            finally
            {
                _initialBeaconLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reconciling initial beacons after startup state change");
        }
    }

    [RelayCommand]
    public async Task StartLocationTrackingAsync()
    {
        // Permission belongs to the feature: the prompt appears when the operator
        // starts tracking, not on every launch. The coordinator keeps one worker for
        // every page that needs fixes.
        bool started = await _locationCoordinator.AcquireAsync(LocationPurpose.Map, requestPermission: true);
        _isTrackingRequested = started;
        await UpdateBeaconPurposeAsync();
    }

    [RelayCommand]
    public void StopLocationTracking()
    {
        _isTrackingRequested = false;
        _beaconPurposeHeld = false;
        _locationCoordinator.Release(LocationPurpose.Beacon);
        _locationCoordinator.Release(LocationPurpose.Map);
    }

    partial void OnIsDynamicBeaconingEnabledChanged(bool value) => _ = UpdateBeaconPurposeAsync();

    /// <summary>
    /// Holds the beacon purpose only while tracking is requested and dynamic
    /// beaconing is enabled, so disabling beaconing lets the worker stop when the map
    /// no longer needs it.
    /// </summary>
    /// <remarks>
    /// Both the toggle and the tracking start can call this at once, so the decision
    /// and the platform call are serialized: two runs that each read the old flag
    /// would otherwise acquire twice or release a purpose the other still needs.
    /// </remarks>
    private async Task UpdateBeaconPurposeAsync()
    {
        await _beaconPurposeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool shouldHold = _isTrackingRequested && IsDynamicBeaconingEnabled;
            if (shouldHold == _beaconPurposeHeld)
            {
                return;
            }

            if (shouldHold)
            {
                try
                {
                    // The acquire can be refused: keeping the flag false makes the next
                    // toggle or location start try again instead of believing a worker
                    // runs that never started.
                    _beaconPurposeHeld = await _locationCoordinator.AcquireAsync(LocationPurpose.Beacon);
                    if (!_beaconPurposeHeld)
                    {
                        _logger.LogWarning("Location tracking did not start for beaconing");
                    }
                }
                catch (Exception ex)
                {
                    _beaconPurposeHeld = false;
                    _logger.LogError(ex, "Could not start location tracking for beaconing");
                }

                return;
            }

            _beaconPurposeHeld = false;
            _locationCoordinator.Release(LocationPurpose.Beacon);
        }
        finally
        {
            _beaconPurposeGate.Release();
        }
    }

    [RelayCommand]
    public async Task SendManualBeaconAsync() => await _beaconTransmissionService.SendManualBeaconAsync(_locationCoordinator.Current?.Location);

    /// <summary>
    /// Forwards viewport resolution changes to the layer services that size their
    /// drawing in screen units, so the beacons re-cluster and the heading arrow keeps
    /// its on-screen size as the operator zooms.
    /// </summary>
    public void UpdateMapResolution(double resolution)
    {
        _userLocationLayerService.SetResolution(resolution);
        _receivedBeaconsLayerService.SetResolution(resolution);
    }

    /// <summary>
    /// Handles beacon click events from the map view.
    /// </summary>
    /// <param name="callsign">The callsign of the clicked beacon.</param>
    public void OnBeaconClicked(string callsign)
    {
        if (string.IsNullOrEmpty(callsign))
        {
            return;
        }

        // Remember the choice on the layer service: the marker set is rebuilt from the
        // database on every packet, so a selection held only by the clicked feature
        // would be lost on the next update.
        _receivedBeaconsLayerService.SelectStation(callsign);

        PacketDetailsViewModel vm = _packetDetailsFactory.Create(callsign);
        _navigationService.NavigateTo(vm);
    }

    /// <summary>
    /// Handles object/item click events from the map view.
    /// </summary>
    /// <param name="name">The name of the clicked object or item.</param>
    public void OnObjectClicked(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        ObjectDetailsViewModel vm = _objectDetailsFactory.Create(name);
        _navigationService.NavigateTo(vm);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Leaving the page releases only the purposes this page holds; another page
        // may still need the worker.
        StopLocationTracking();

        _portService.PortsChanged -= OnPortsChanged;
        _locationCoordinator.LocationChanged -= OnLocationUpdated;
        _beaconTransmissionService.BeaconStatusChanged -= OnBeaconStatusChanged;
        _permissionAttention.Changed -= OnPermissionAttentionChanged;
        _initialBeaconLock.Dispose();
        // The beacon-purpose gate is not disposed: a toggle can still be unwinding
        // when the page goes away, and releasing a disposed gate would fault a task
        // nobody observes. The semaphore owns no wait handle while it is uncontended.
    }
}
