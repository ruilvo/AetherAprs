// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Data.Entities;
using AetherAprs.Factories.ViewModels;
using AetherAprs.Localization;
using AetherAprs.Models;
using AetherAprs.Models.Aprs;
using AetherAprs.Services.Location;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Services.UI;
using AetherAprs.ViewModels.Components;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Geo.Abstractions.Interfaces;
using Geo.Geodesy;

using Microsoft.Extensions.Logging;

namespace AetherAprs.ViewModels.Pages;

/// <summary>
/// ViewModel for packet details page showing all packets from a specific callsign,
/// with tabs for history, position trail, raw packets, and weather/status/telemetry,
/// plus distance &amp; bearing from the user's current location.
/// </summary>
public partial class PacketDetailsViewModel(
    IPacketQueryService packetQueryService,
    INavigationService navigationService,
    IConversationViewModelFactory conversationFactory,
    ILocationCoordinator locationCoordinator,
    ICompassService compassService,
    IPortService portService,
    IUiDispatcher uiDispatcher,
    ILogger<PacketDetailsViewModel> logger) : ViewModelBase, IOverlayRetireable
{
    private const int PageSize = 50;

    private readonly IGeodeticCalculator _geodeticCalculator = new SpheroidCalculator(Spheroid.Wgs84);
    private readonly IPortService _portService = portService ?? throw new ArgumentNullException(nameof(portService));

    // Port names change rarely and the page is short-lived, so the lookup is cached
    // rather than re-read for every row in a page.
    private readonly Dictionary<Guid, string> _portNames = [];
    private double? _bearingDegrees;

    // A station can have thousands of rows. The page loads one page at a time using
    // the (timestamp, id) pair of the oldest loaded row as a cursor, so the view can
    // virtualize the lists instead of materializing the entire history up front and
    // rows that share a timestamp are still visited exactly once.
    private PacketPageCursor? _pageCursor;
    private bool _isLoadingPage;
    private bool _retired;

    [ObservableProperty]
    public partial string Callsign { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Title { get; set; } = Strings.Get("PacketDetailsTitle");

    [ObservableProperty]
    public partial ObservableCollection<PacketRecord> Packets { get; set; } = [];

    /// <summary>
    /// The same packets as <see cref="Packets"/>, wrapped with their receipt and
    /// protocol times, provenance and decoded fields for display.
    /// </summary>
    [ObservableProperty]
    public partial ObservableCollection<PacketDetailItemViewModel> PacketDetails { get; set; } = [];

    [ObservableProperty]
    public partial ObservableCollection<PacketRecord> PositionHistory { get; set; } = [];

    /// <summary>
    /// The position rows as they are presented, so the tab shows receipt time as well
    /// as the decoded movement fields.
    /// </summary>
    [ObservableProperty]
    public partial ObservableCollection<PacketDetailItemViewModel> PositionDetails { get; set; } = [];

    [ObservableProperty]
    public partial ObservableCollection<PacketRecord> WeatherStatusTelemetry { get; set; } = [];

    /// <summary>
    /// The weather/status/telemetry rows as they are presented.
    /// </summary>
    [ObservableProperty]
    public partial ObservableCollection<PacketDetailItemViewModel> WeatherStatusTelemetryDetails { get; set; } = [];

    public bool HasPackets => Packets.Count > 0;

    public bool HasPositionHistory => PositionHistory.Count > 0;

    public bool HasWeatherStatusTelemetry => WeatherStatusTelemetry.Count > 0;

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial int SelectedTabIndex { get; set; }

    [ObservableProperty]
    public partial bool HasDistance { get; set; }

    [ObservableProperty]
    public partial string DistanceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BearingText { get; set; } = string.Empty;

    /// <summary>
    /// Rotation, in degrees, of the whole compass rose so that its <c>N</c> marker
    /// indicates true north relative to the screen.
    /// </summary>
    /// <remarks>
    /// The needle is fixed and points up: it is the direction the phone is facing.
    /// Rotating the rose by the negative heading is what makes "up" mean "where the
    /// operator is looking", so turning until the station marker sits under the
    /// needle actually points the phone at the station.
    /// </remarks>
    [ObservableProperty]
    public partial double CompassRoseAngleDegrees { get; set; }

    /// <summary>
    /// Absolute bearing of the station, in degrees clockwise from north, used to
    /// place the station marker on the (already rotated) compass rose.
    /// </summary>
    [ObservableProperty]
    public partial double StationBearingDegrees { get; set; }

    /// <summary>
    /// True while older packets remain, so the page can request the next page when the
    /// list reaches its end.
    /// </summary>
    [ObservableProperty]
    public partial bool HasMore { get; set; }

    public void Initialize(string callsign)
    {
        logger.LogInformation("Initializing PacketDetailsViewModel with callsign: {Callsign}", callsign);
        Callsign = callsign;
        Title = Strings.Format("PacketsFromCallsign", callsign);

        locationCoordinator.LocationChanged += OnLocationUpdated;
        compassService.HeadingUpdated += OnHeadingUpdated;
        compassService.StartListening();

        // The details page needs distance and bearing while it is open, even after the
        // home page that also uses the fix is gone.
        _ = AcquireLocationPurposeAsync();

        _retired = false;
        HasMore = true;
        _ = LoadNextPageAsync();
    }

    private async Task AcquireLocationPurposeAsync()
    {
        try
        {
            bool started = await locationCoordinator.AcquireAsync(LocationPurpose.Map).ConfigureAwait(true);
            if (!started)
            {
                logger.LogWarning("Location tracking did not start for the packet details page");
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not track location for the packet details page");
        }
    }

    /// <inheritdoc />
    public void OnRetiredFromOverlay()
    {
        _retired = true;
        locationCoordinator.LocationChanged -= OnLocationUpdated;
        locationCoordinator.Release(LocationPurpose.Map);
        compassService.HeadingUpdated -= OnHeadingUpdated;
        compassService.StopListening();
    }

    /// <summary>
    /// The coordinator raises fixes on the tracking worker's thread and the compass
    /// raises headings on the sensor thread; every published property is written on
    /// the UI thread instead.
    /// </summary>
    private void OnLocationUpdated(object? sender, LocationSnapshot snapshot) => uiDispatcher.Post(UpdateDistanceAndBearing);

    /// <summary>
    /// A heading change only moves the compass rose, so it is marshalled the same way
    /// a fix is rather than mutating observable state from the sensor callback.
    /// </summary>
    private void OnHeadingUpdated(object? sender, double heading) => uiDispatcher.Post(UpdateDistanceAndBearing);

    /// <summary>
    /// Appends the next page of packets. Invoked by the page when a list reaches its end.
    /// </summary>
    [RelayCommand]
    private Task LoadMoreAsync() => LoadNextPageAsync();

    private async Task LoadNextPageAsync()
    {
        if (_isLoadingPage || !HasMore)
        {
            return;
        }

        _isLoadingPage = true;
        IsLoading = true;
        try
        {
            logger.LogInformation("Loading packets for callsign: {Callsign} before cursor {Cursor}", Callsign, _pageCursor);

            IReadOnlyList<PacketRecord> page = await packetQueryService
                .GetPacketsByCallsignPageAsync(Callsign, _pageCursor, PageSize).ConfigureAwait(false);

            // The overlay may have been dismissed while the query was running; the
            // collection must not grow after the page stops observing it.
            if (_retired)
            {
                return;
            }

            logger.LogInformation("Found {Count} packets for callsign {Callsign}", page.Count, Callsign);

            AppendPage(page);

            // A short page means the history is exhausted. Any full page may be the
            // last, so the next request cheaply confirms it with one extra empty page.
            HasMore = page.Count == PageSize;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load packets for {Callsign}", Callsign);
            HasMore = false;
        }
        finally
        {
            _isLoadingPage = false;
            IsLoading = false;
            OnPropertyChanged(nameof(HasPackets));
            OnPropertyChanged(nameof(HasPositionHistory));
            OnPropertyChanged(nameof(HasWeatherStatusTelemetry));
        }
    }

    private void AppendPage(IReadOnlyList<PacketRecord> page)
    {
        PacketPageCursor? oldest = null;
        foreach (PacketRecord packet in page)
        {
            // The raw records stay the paging source; the presentation collection is
            // built alongside it so the view binds to decoded values, not entities.
            PacketDetailItemViewModel item = new(packet, ResolvePortName(packet.PortId));
            Packets.Add(packet);
            PacketDetails.Add(item);

            if (packet.Position != null)
            {
                PositionHistory.Add(packet);
                PositionDetails.Add(item);
            }

            if (packet.Weather != null || packet.Status != null
                || packet.Telemetry != null || packet.Capabilities != null)
            {
                WeatherStatusTelemetry.Add(packet);
                WeatherStatusTelemetryDetails.Add(item);
            }

            PacketPageCursor candidate = PacketPageCursor.FromPacket(packet);
            if (oldest is not { } current || IsOlder(candidate, current))
            {
                oldest = candidate;
            }
        }

        if (oldest is { } cursor)
        {
            _pageCursor = cursor;
        }

        UpdateDistanceAndBearing();
    }

    /// <summary>
    /// Ordering helper mirroring the query: a row is older when its receipt time is
    /// earlier, or when the timestamps match and its id is smaller.
    /// </summary>
    private static bool IsOlder(PacketPageCursor candidate, PacketPageCursor current) =>
        candidate.Timestamp < current.Timestamp ||
        (candidate.Timestamp == current.Timestamp && candidate.Id < current.Id);

    /// <summary>
    /// Resolves the display name of the port a packet arrived on. Packets written
    /// before ports were recorded, or whose port was deleted, render as unknown.
    /// </summary>
    private string? ResolvePortName(Guid? portId)
    {
        if (portId is not { } id)
        {
            return null;
        }

        if (_portNames.TryGetValue(id, out string? cached))
        {
            return cached;
        }

        string? name = _portService.Ports
            .FirstOrDefault(port => port.Id == id)?.Name;
        if (!string.IsNullOrEmpty(name))
        {
            _portNames[id] = name;
        }

        return name;
    }

    private void UpdateDistanceAndBearing()
    {
        LocationData? userLocation = locationCoordinator.Current?.Location;
        PositionDataRecord? latestPosition = Packets.FirstOrDefault(p => p.Position != null)?.Position;

        if (userLocation is null || latestPosition is null)
        {
            HasDistance = false;
            DistanceText = string.Empty;
            BearingText = string.Empty;
            CompassRoseAngleDegrees = RoseAngleFor(null);
            StationBearingDegrees = 0;
            return;
        }

        GeodeticLine? line = _geodeticCalculator.CalculateOrthodromicLine(
            userLocation.Location,
            latestPosition.Location);

        if (line is null)
        {
            // Identical points: zero distance and undefined bearing.
            _bearingDegrees = 0;
            HasDistance = true;
            DistanceText = Strings.Format("DistanceMetersFormat", 0);
            BearingText = Strings.Format("BearingDegreesFormat", 0);
            UpdateCompassAngles();
            return;
        }

        double distanceMeters = line.Distance.SiValue;
        double bearingDegrees = line.Bearing12;

        _bearingDegrees = bearingDegrees;
        HasDistance = true;
        DistanceText = distanceMeters < 1000
            ? Strings.Format("DistanceMetersFormat", distanceMeters)
            : Strings.Format("DistanceKilometersFormat", distanceMeters / 1000.0);

        BearingText = Strings.Format("BearingDegreesFormat", bearingDegrees);
        UpdateCompassAngles();
    }

    private void UpdateCompassAngles()
    {
        double? heading = compassService.HeadingDegrees;
        CompassRoseAngleDegrees = RoseAngleFor(heading);

        StationBearingDegrees = _bearingDegrees is double bearing
            ? NormalizeDegrees(bearing)
            : 0;
    }

    /// <summary>
    /// The rotation that keeps the rose's north marker pointing at true north.
    /// </summary>
    /// <param name="heading">The device heading, or <see langword="null"/> when unknown.</param>
    /// <returns>
    /// The rose rotation in degrees. Without a heading the rose stays north-up, which
    /// is the only honest thing an unknown orientation can claim.
    /// </returns>
    private static double RoseAngleFor(double? heading) =>
        heading.HasValue ? NormalizeDegrees(-heading.Value) : 0;

    private static double NormalizeDegrees(double value)
    {
        double result = value % 360.0;
        return result < 0 ? result + 360.0 : result;
    }

    [RelayCommand]
    private void SendMessage()
    {
        // Navigate to messages page and open conversation with this callsign
        navigationService.NavigateTo<MessagesViewModel>();

        // The message is addressed to the station, so the SSID is part of the
        // destination; dropping it would deliver to N0CALL instead of N0CALL-7.
        if (Models.Aprs.Callsign.TryParse(Callsign, out Callsign callsign))
        {
            AprsAddress address = AprsAddress.FromCallsign(callsign);
            ConversationViewModel conversationVm = conversationFactory.Create(address);
            navigationService.NavigateTo(conversationVm);
        }
        else
        {
            logger.LogError("Failed to parse callsign {Callsign}", Callsign);
        }
    }
}
