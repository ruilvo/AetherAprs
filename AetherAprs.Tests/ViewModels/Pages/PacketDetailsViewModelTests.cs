// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Data.Entities;
using AetherAprs.Factories.ViewModels;
using AetherAprs.Models;
using AetherAprs.Models.Aprs;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Services.UI;
using AetherAprs.Tests.Helpers;
using AetherAprs.ViewModels.Pages;

using Geo;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.ViewModels.Pages;

public sealed class PacketDetailsViewModelTests : TestFixtureBase
{
    private static LocationData CreateLocation(double latitude, double longitude) =>
        new()
        {
            Location = new Coordinate(latitude, longitude),
            Accuracy = 10,
            Timestamp = DateTimeOffset.UtcNow
        };

    private static PacketRecord PositionPacket(double latitude, double longitude, long id = 1, DateTime? timestamp = null) =>
        new()
        {
            Id = id,
            SourceBase = "N0CALL",
            SourceSsid = AprsSsid.AdditionalStation1,
            PacketType = "Position",
            RawInfo = "!",
            Timestamp = timestamp ?? DateTime.UtcNow,
            Position = new PositionDataRecord
            {
                Location = new Coordinate(latitude, longitude)
            }
        };

    private static PacketDetailsViewModel CreateViewModel(
        IPacketQueryService query,
        FakeLocationCoordinator locationTracking,
        ICompassService compass,
        IPortService? portService = null) =>
        new(
            query,
            Substitute.For<INavigationService>(),
            Substitute.For<IConversationViewModelFactory>(),
            locationTracking,
            compass,
            portService ?? CreatePortService(),
            SynchronousUiDispatcher.Instance,
            NullLogger<PacketDetailsViewModel>.Instance);

    /// <summary>An idle port service: the details page reads names, nothing else.</summary>
    private static IPortService CreatePortService(params PortConfig[] ports)
    {
        IPortService portService = Substitute.For<IPortService>();
        portService.Ports.Returns(ports);
        return portService;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task Initialize_PartitionsPacketsIntoTabs()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>(
            [
                PositionPacket(38.5, -9.0, 1),
                PositionPacket(38.6, -9.1, 2),
                new PacketRecord
                {
                    Id = 3,
                    SourceBase = "N0CALL",
                    SourceSsid = AprsSsid.AdditionalStation1,
                    PacketType = "Weather",
                    Timestamp = DateTime.UtcNow,
                    Weather = new WeatherDataRecord { Temperature = 72.0 }
                },
                new PacketRecord
                {
                    Id = 4,
                    SourceBase = "N0CALL",
                    SourceSsid = AprsSsid.AdditionalStation1,
                    PacketType = "Status",
                    Timestamp = DateTime.UtcNow,
                    Status = new StatusDataRecord { Text = "On air" }
                }
            ]));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        ICompassService compass = Substitute.For<ICompassService>();

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        Assert.Equal(4, vm.Packets.Count);
        Assert.Equal(2, vm.PositionHistory.Count);
        Assert.Equal(2, vm.WeatherStatusTelemetry.Count);
        Assert.True(vm.HasPackets);
        Assert.True(vm.HasPositionHistory);
        Assert.True(vm.HasWeatherStatusTelemetry);
    }

    [Fact]
    public async Task Initialize_WithoutPackets_KeepsEveryTabInItsEmptyState()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>([]));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        ICompassService compass = Substitute.For<ICompassService>();

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        Assert.False(vm.HasPackets);

        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        Assert.Empty(vm.Packets);
        Assert.False(vm.HasPackets);
        Assert.False(vm.HasPositionHistory);
        Assert.False(vm.HasWeatherStatusTelemetry);
    }

    [Fact]
    public async Task DistanceAndBearing_ComputedFromUserLocation()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>(
                [PositionPacket(38.5, -9.01, 1)]));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.SetLocation(CreateLocation(38.5, -9.0));
        ICompassService compass = Substitute.For<ICompassService>();
        compass.HeadingDegrees.Returns((double?)null);

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        Assert.True(vm.HasDistance);
        Assert.NotEmpty(vm.DistanceText);
        Assert.NotEmpty(vm.BearingText);
        // Due west: bearing of ~270 degrees (clockwise from north). With no heading
        // the rose stays north-up because an unknown orientation cannot claim one.
        Assert.Equal(0.0, vm.CompassRoseAngleDegrees);
        Assert.Equal(270.0, vm.StationBearingDegrees, 1.0);
    }

    [Fact]
    public async Task CompassRose_RotatesByTheNegatedHeading_AndTheStationKeepsItsAbsoluteBearing()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>(
                [PositionPacket(38.5, -9.01, 1)]));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.SetLocation(CreateLocation(38.5, -9.0));
        ICompassService compass = Substitute.For<ICompassService>();
        compass.HeadingDegrees.Returns((double?)45.0);

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        // The station keeps its absolute bearing on the rose, and the rose itself is
        // rotated by the negated heading: on screen the marker therefore lands at
        // bearing - heading, which is what puts it under the needle when facing it.
        Assert.Equal(270.0, vm.StationBearingDegrees, 1.0);
        Assert.Equal(315.0, vm.CompassRoseAngleDegrees, 1.0);
    }

    [Fact]
    public async Task NoDistance_WhenUserLocationUnavailable()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>(
                [PositionPacket(38.5, -9.01, 1)]));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        ICompassService compass = Substitute.For<ICompassService>();

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        Assert.False(vm.HasDistance);
        Assert.Empty(vm.DistanceText);
        Assert.Empty(vm.BearingText);
        Assert.Equal(0.0, vm.CompassRoseAngleDegrees);
        Assert.Equal(0.0, vm.StationBearingDegrees);
    }

    [Fact]
    public async Task LocationUpdated_RecomputesDistance()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>(
                [PositionPacket(38.5, -9.01, 1)]));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        ICompassService compass = Substitute.For<ICompassService>();

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        Assert.False(vm.HasDistance);

        // User location becomes available after load.
        locationTracking.SetLocation(CreateLocation(38.5, -9.0));
        locationTracking.SetLocation(CreateLocation(38.5, -9.0));

        Assert.True(vm.HasDistance);
        Assert.NotEmpty(vm.DistanceText);
    }

    [Fact]
    public void OnRetiredFromOverlay_StopsCompassAndUnsubscribes()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        ICompassService compass = Substitute.For<ICompassService>();

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");

        compass.Received(1).StartListening();

        vm.OnRetiredFromOverlay();

        compass.Received(1).StopListening();

        // Raising events after retirement must not throw (subscriptions removed).
        locationTracking.SetLocation(CreateLocation(38.5, -9.0));
        compass.HeadingUpdated += Raise.Event<EventHandler<double>>(compass, 45.0);
    }

    private static IReadOnlyList<PacketRecord> CreatePage(long newestId, int count)
    {
        // Ids descend with receipt time so the page is ordered the way the query
        // orders it: newest first by timestamp, then by id.
        DateTime newerThan = DateTime.UtcNow.AddSeconds(newestId);
        List<PacketRecord> page = [];
        for (int index = 0; index < count; index++)
        {
            long id = newestId - index;
            page.Add(PositionPacket(38.5, -9.0, id, newerThan.AddSeconds(-index)));
        }

        return page;
    }

    [Fact]
    public async Task Initialize_LoadsOnlyTheFirstPage()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(CreatePage(newestId: 100, count: 50)));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        ICompassService compass = Substitute.For<ICompassService>();

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        // A full history is not materialized at once: the page holds one page of rows
        // and asks for the rest only when a list reaches its end.
        Assert.Equal(50, vm.Packets.Count);
        Assert.Equal(50, vm.PositionHistory.Count);
        Assert.True(vm.HasMore);
    }

    [Fact]
    public async Task Initialize_ResolvesThePortNameAndBuildsThePresentedRows()
    {
        Guid portId = Guid.NewGuid();
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>(
            [
                new PacketRecord
                {
                    Id = 1,
                    SourceBase = "N0CALL",
                    SourceSsid = AprsSsid.AdditionalStation1,
                    PacketType = "Position",
                    RawInfo = "!",
                    Timestamp = DateTime.UtcNow,
                    PortId = portId,
                    Position = new PositionDataRecord { Location = new Coordinate(38.5, -9.0) }
                },
                new PacketRecord
                {
                    Id = 2,
                    SourceBase = "N0CALL",
                    SourceSsid = AprsSsid.AdditionalStation1,
                    PacketType = "Status",
                    Timestamp = DateTime.UtcNow,
                    Status = new StatusDataRecord { Text = "On air" }
                }
            ]));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        IPortService portService = CreatePortService(new PortConfig { Id = portId, Name = "APRS-IS" });

        PacketDetailsViewModel vm = CreateViewModel(
            query,
            locationTracking,
            Substitute.For<ICompassService>(),
            portService);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        // Each presented row is paired with the raw record the paging cursor uses.
        Assert.Equal(2, vm.PacketDetails.Count);
        Assert.Equal(vm.Packets.Select(packet => packet.Id), vm.PacketDetails.Select(detail => detail.PacketId));
        Assert.Single(vm.PositionDetails);
        Assert.Single(vm.WeatherStatusTelemetryDetails);

        // The port name is resolved once and cached for the page.
        Assert.Contains(
            vm.PacketDetails[0].Provenance,
            field => field.Label == AetherAprs.Localization.Strings.Get("Port") && field.Value == "APRS-IS");
        Assert.Contains(
            vm.PacketDetails[1].Provenance,
            field => field.Value == AetherAprs.Localization.Strings.Get("PacketDetailPortUnknown"));
    }

    [Fact]
    public async Task LoadMore_AppendsTheNextPageFromTheOldestLoadedId()
    {
        IReadOnlyList<PacketRecord> firstPage = CreatePage(newestId: 100, count: 50);
        IReadOnlyList<PacketRecord> secondPage = CreatePage(newestId: 50, count: 50);
        PacketPageCursor firstCursor = PacketPageCursor.FromPacket(firstPage[^1]);
        PacketPageCursor secondCursor = PacketPageCursor.FromPacket(secondPage[^1]);

        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(firstPage));
        query.GetPacketsByCallsignPageAsync("N0CALL-1", firstCursor, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(secondPage));
        query.GetPacketsByCallsignPageAsync("N0CALL-1", secondCursor, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>([]));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        ICompassService compass = Substitute.For<ICompassService>();

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        await vm.LoadMoreCommand.ExecuteAsync(null);

        // The cursor is the (timestamp, id) pair of the oldest row already shown, so
        // pages neither repeat nor skip a row even when several packets share a
        // timestamp.
        await query.Received(1).GetPacketsByCallsignPageAsync(
            "N0CALL-1", firstCursor, 50, Arg.Any<CancellationToken>());
        Assert.Equal(100, vm.Packets.Count);
        Assert.Equal(100, vm.PositionHistory.Count);
        Assert.Equal(1, vm.Packets[^1].Id);
        Assert.True(vm.HasMore);

        await vm.LoadMoreCommand.ExecuteAsync(null);

        // A short page ends the history; the list keeps everything already shown.
        Assert.Equal(100, vm.Packets.Count);
        Assert.False(vm.HasMore);
    }

    [Fact]
    public async Task LoadMore_AfterAShortPage_DoesNotQueryAgain()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(CreatePage(newestId: 3, count: 3)));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        ICompassService compass = Substitute.For<ICompassService>();

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);

        Assert.False(vm.HasMore);

        await vm.LoadMoreCommand.ExecuteAsync(null);

        await query.Received(1).GetPacketsByCallsignPageAsync(
            "N0CALL-1", Arg.Any<PacketPageCursor?>(), 50, Arg.Any<CancellationToken>());
        Assert.Equal(3, vm.Packets.Count);
    }

    [Fact]
    public async Task RetiredOverlay_DoesNotAppendALatePage()
    {
        TaskCompletionSource<IReadOnlyList<PacketRecord>> pending = new();
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(pending.Task);

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;
        ICompassService compass = Substitute.For<ICompassService>();

        PacketDetailsViewModel vm = CreateViewModel(query, locationTracking, compass);
        vm.Initialize("N0CALL-1");
        vm.OnRetiredFromOverlay();

        pending.SetResult(CreatePage(newestId: 5, count: 5));
        await WaitUntilAsync(() => !vm.IsLoading);

        Assert.Empty(vm.Packets);
        Assert.False(vm.HasPackets);
    }

    [Fact]
    public async Task LoadMore_WithASharedTimestamp_ContinuesFromTheOldestRow()
    {
        // Every row shares one timestamp, so the cursor must carry both halves of the
        // ordering key to keep paging. A full first page keeps HasMore true.
        DateTime sharedTimestamp = new(2026, 11, 27, 6, 0, 0, DateTimeKind.Utc);
        List<PacketRecord> all = [];
        for (int index = 0; index < 51; index++)
        {
            all.Add(PositionPacket(38.5, -9.0, 100 - index, sharedTimestamp));
        }

        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetPacketsByCallsignPageAsync("N0CALL-1", null, 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>([.. all.Take(50)]));
        query.GetPacketsByCallsignPageAsync("N0CALL-1", new PacketPageCursor(51, sharedTimestamp), 50, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>([.. all.Skip(50)]));

        FakeLocationCoordinator locationTracking = new();
        locationTracking.Location = null;

        PacketDetailsViewModel vm = new(
            query,
            Substitute.For<INavigationService>(),
            Substitute.For<IConversationViewModelFactory>(),
            locationTracking,
            Substitute.For<ICompassService>(),
            CreatePortService(),
            SynchronousUiDispatcher.Instance,
            NullLogger<PacketDetailsViewModel>.Instance);
        vm.Initialize("N0CALL-1");
        await WaitUntilAsync(() => !vm.IsLoading);
        Assert.True(vm.HasMore);

        // Act
        await vm.LoadMoreCommand.ExecuteAsync(null);

        // Assert
        await query.Received(1).GetPacketsByCallsignPageAsync(
            "N0CALL-1", new PacketPageCursor(51, sharedTimestamp), 50, Arg.Any<CancellationToken>());
        Assert.Equal(51, vm.Packets.Count);
        Assert.Equal(51, vm.Packets.Select(packet => packet.Id).Distinct().Count());
    }
}
