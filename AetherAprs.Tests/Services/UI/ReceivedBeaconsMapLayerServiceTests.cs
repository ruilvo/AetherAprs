// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration.Settings;
using AetherAprs.Data.Entities;
using AetherAprs.Imaging;
using AetherAprs.Models.Aprs;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Maintenance;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Ports;
using AetherAprs.Services.UI;
using AetherAprs.Tests.Helpers;

using Geo;

using Mapsui;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using SkiaSharp;

using Xunit;

namespace AetherAprs.Tests.Services.UI;

public sealed class ReceivedBeaconsMapLayerServiceTests : IDisposable
{
    private readonly IAprsSymbolBitmapProvider _bitmapProvider = Substitute.For<IAprsSymbolBitmapProvider>();
    private readonly AprsSymbolMapConverter _converter;
    private readonly IPacketQueryService _queryService = Substitute.For<IPacketQueryService>();
    private readonly IPacketStorageService _storageService = Substitute.For<IPacketStorageService>();
    private readonly IPacketViewFilterService _filterService = Substitute.For<IPacketViewFilterService>();
    private readonly IConfigurationService _configurationService = Substitute.For<IConfigurationService>();

    public ReceivedBeaconsMapLayerServiceTests()
    {
        _bitmapProvider.GetSymbolBitmap(Arg.Any<Symbol>()).Returns(new SKBitmap(32, 32));
        _converter = new AprsSymbolMapConverter(_bitmapProvider);
        _configurationService.Current.Returns(new AppSettings());
        _filterService.GetVisiblePortIds().Returns([]);
    }

    [Fact]
    public void Dispose_StopsReactingToStoredPackets()
    {
        ReceivedBeaconsMapLayerService service = CreateService();

        service.Dispose();
        _storageService.PacketStored += Raise.Event();

        _queryService.DidNotReceiveWithAnyArgs()
            .GetMostRecentPositionPacketsAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Dispose_LeavesTheSharedSymbolConverterUsable()
    {
        ReceivedBeaconsMapLayerService service = CreateService();

        service.Dispose();

        // The converter and its provider are application-lifetime singletons; a map
        // teardown must not poison the symbol pickers that share them.
        Assert.NotNull(_converter.CreateImageStyle(new Symbol(SymbolTable.Primary, SymbolCode.HyphenMinus), 0.25));
        _bitmapProvider.DidNotReceive().Dispose();
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        ReceivedBeaconsMapLayerService service = CreateService();

        service.Dispose();
        service.Dispose();
    }

    [Fact]
    public async Task NewerRebuild_CancelsTheSupersededRun()
    {
        // Arrange - the first query blocks until the test releases it, so a second
        // packet can arrive while the first rebuild is still in flight.
        TaskCompletionSource<IReadOnlyDictionary<string, PacketRecord>> firstQuery = new();
        CancellationToken observedToken = default;
        _filterService.GetVisiblePortIds().Returns([]);
        _queryService
            .GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                observedToken = call.ArgAt<CancellationToken>(2);
                return firstQuery.Task;
            });

        ReceivedBeaconsMapLayerService service = CreateService();

        // Act - the first rebuild starts and parks inside the query.
        _storageService.PacketStored += Raise.Event();
        _storageService.PacketStored += Raise.Event();

        // Assert - the superseded run observes cancellation instead of finishing
        // against the stale dataset.
        await WaitUntilAsync(() => observedToken.IsCancellationRequested);

        Assert.True(observedToken.CanBeCanceled);
        Assert.True(observedToken.IsCancellationRequested);

        // Release the query so the loop can start the replacement; disposal must stay
        // a clean stop for the pending run.
        firstQuery.SetResult(new Dictionary<string, PacketRecord>());
        _queryService.GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(
                new Dictionary<string, PacketRecord>()));
        service.Dispose();
    }

    [Fact]
    public async Task Dispose_CancelsAnInFlightRebuild()
    {
        // Arrange
        TaskCompletionSource<IReadOnlyDictionary<string, PacketRecord>> pending = new();
        CancellationToken observedToken = default;
        _filterService.GetVisiblePortIds().Returns([]);
        _queryService
            .GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                observedToken = call.ArgAt<CancellationToken>(2);
                return pending.Task;
            });

        ReceivedBeaconsMapLayerService service = CreateService();
        _storageService.PacketStored += Raise.Event();

        // Act
        service.Dispose();

        // Assert - teardown stops the worker rather than letting it render into the
        // layers that were just cleared.
        Assert.True(observedToken.IsCancellationRequested);
        pending.SetResult(new Dictionary<string, PacketRecord>());
    }

    [Fact]
    public async Task PacketBurstDuringARebuild_QueuesExactlyOneReplacement()
    {
        // Arrange - the first query only completes when the test releases it, so the
        // whole burst provably lands while that run is still in flight and the latch
        // has to coalesce it into one superseded run plus exactly one replacement.
        int calls = 0;
        List<CancellationToken> tokens = [];
        TaskCompletionSource<IReadOnlyDictionary<string, PacketRecord>> firstQuery = new();
        _filterService.GetVisiblePortIds().Returns([]);
        _queryService
            .GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                CancellationToken token = call.ArgAt<CancellationToken>(2);
                tokens.Add(token);
                calls++;
                return calls == 1
                    ? firstQuery.Task
                    : Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(
                        new Dictionary<string, PacketRecord>());
            });

        ReceivedBeaconsMapLayerService service = CreateService();

        // Act - park the first rebuild inside its query, then raise the burst. Nothing
        // can advance between the events because only the test can release that query.
        _storageService.PacketStored += Raise.Event();
        await WaitUntilAsync(() => calls >= 1);

        for (int index = 0; index < 5; index++)
        {
            _storageService.PacketStored += Raise.Event();
        }

        await WaitUntilAsync(() => tokens[0].IsCancellationRequested);
        firstQuery.SetResult(new Dictionary<string, PacketRecord>());

        // Assert - the five late events cancelled the first run and produced exactly
        // one more query, not five.
        await WaitUntilAsync(() => calls >= 2);

        Assert.Equal(2, calls);
        Assert.True(tokens[0].IsCancellationRequested);
        Assert.All(tokens, token => Assert.True(token.CanBeCanceled));

        service.Dispose();
    }

    [Fact]
    public void SelectedStation_StaysOutOfTheClusterAcrossRebuilds()
    {
        // Arrange - three stations sit on the same spot, so they cluster into one
        // bubble while the map is zoomed out.
        Guid portId = Guid.NewGuid();
        ConfigureVisiblePort(portId, ownCallsign: "N0CALL");
        Dictionary<string, PacketRecord> positions = new()
        {
            ["K0AAA"] = PositionRecord("K0AAA", portId),
            ["K0BBB"] = PositionRecord("K0BBB", portId),
            ["K0CCC"] = PositionRecord("K0CCC", portId),
        };
        _queryService.GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(positions));

        ReceivedBeaconsMapLayerService service = CreateService();
        service.SetResolution(1);
        _storageService.PacketStored += Raise.Event();

        // A single cluster bubble replaces all three markers at this zoom.
        Assert.Single(Features(service));
        Assert.Contains("Cluster", Features(service)[0].Fields);

        // Act - the operator selects one of the clustered stations, then a new packet
        // arrives and the layer rebuilds from the database.
        service.SelectStation("K0aAa");
        _storageService.PacketStored += Raise.Event();

        // Assert - the selection is matched case-insensitively, kept as its own marker
        // instead of disappearing into the bubble, and survives the rebuild.
        Assert.Equal("K0aAa", service.SelectedCallsign);

        List<string> markers = [.. Features(service)
            .Where(feature => feature["Callsign"] as string is not null)
            .Select(feature => (string)feature["Callsign"]!)];
        Assert.Contains("K0AAA", markers);

        // The other two still cluster together.
        Assert.Contains(Features(service), feature =>
            feature["Cluster"] is true && feature["Count"] is 2);

        service.Dispose();
    }

    [Fact]
    public void OwnStation_StaysOutOfTheCluster()
    {
        // Arrange - the operator's own station reports on top of another station.
        Guid portId = Guid.NewGuid();
        ConfigureVisiblePort(portId, ownCallsign: "N0CALL");
        Dictionary<string, PacketRecord> positions = new()
        {
            ["N0CALL"] = PositionRecord("N0CALL", portId),
            ["K0AAA"] = PositionRecord("K0AAA", portId),
        };
        _queryService.GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(positions));

        ReceivedBeaconsMapLayerService service = CreateService();
        service.SetResolution(1);

        // Act
        _storageService.PacketStored += Raise.Event();

        // Assert - the own station is drawn as its own marker and never folded into
        // the cluster bubble, even though both positions coincide.
        Assert.Contains(Features(service), feature => feature["Callsign"] as string == "N0CALL");
        Assert.DoesNotContain(Features(service), feature => feature["Cluster"] is true);

        service.Dispose();
    }

    [Fact]
    public void FilterText_HidesTheStationsItDoesNotMatch()
    {
        // Arrange - the filter typed on the packets page is shared state, so the map
        // narrows to the same stations instead of showing a different set.
        Guid portId = Guid.NewGuid();
        ConfigureVisiblePort(portId, ownCallsign: "N0CALL");
        Dictionary<string, PacketRecord> positions = new()
        {
            ["K0AAA"] = PositionRecord("K0AAA", portId),
            ["K0BBB"] = PositionRecord("K0BBB", portId),
        };
        _queryService.GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(positions));
        _filterService.FilterText.Returns("bbb");

        ReceivedBeaconsMapLayerService service = CreateService();

        // Act
        _storageService.PacketStored += Raise.Event();

        // Assert
        List<string> markers = [.. Features(service)
            .Where(feature => feature["Callsign"] as string is not null)
            .Select(feature => (string)feature["Callsign"]!)];
        Assert.Equal(["K0BBB"], markers);

        service.Dispose();
    }

    [Fact]
    public void FilterText_HidesTheObjectsAndItemsItDoesNotMatch()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        ConfigureVisiblePort(portId, ownCallsign: "N0CALL");
        _queryService.GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(
                new Dictionary<string, PacketRecord>()));
        _filterService.FilterText.Returns("DIGI");

        ReceivedBeaconsMapLayerService service = CreateService();

        // The service arranges empty object and item reads when it is built, so the
        // objects this test needs are arranged after it.
        _queryService.GetMostRecentObjectsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>(
            [
                ObjectRecord("REPEATER1", portId),
                ObjectRecord("DIGI2", portId)
            ]));

        // Act
        _storageService.PacketStored += Raise.Event();

        // Assert
        List<string> labels = [.. Features(service)
            .Where(feature => feature["ObjectName"] as string is not null)
            .Select(feature => (string)feature["ObjectName"]!)];
        Assert.Equal(["DIGI2"], labels);

        service.Dispose();
    }

    [Fact]
    public void Rebuild_ReadsTheStationsFromTheDisplayRangeTheFilterServiceReports()
    {
        // Arrange - the map must never pick its own window: the display range and the
        // search toggle are resolved once, in the shared filter service, and used here.
        DateTimeOffset cutoff = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        _filterService.GetCutoffTime().Returns(cutoff);

        ReceivedBeaconsMapLayerService service = CreateService();

        // Act
        _storageService.PacketStored += Raise.Event();

        // Assert
        _queryService.Received(1).GetMostRecentPositionPacketsAsync(
            Arg.Any<int>(),
            cutoff,
            Arg.Any<CancellationToken>());
        _queryService.Received(1).GetMostRecentObjectsAsync(
            Arg.Any<int>(),
            cutoff,
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
        _queryService.Received(1).GetPositionTrailPointsAsync(
            cutoff,
            Arg.Any<int>(),
            Arg.Any<CancellationToken>());

        service.Dispose();
    }

    [Fact]
    public async Task DataCleared_ForPacketBackedCategories_RebuildsTheLayerFromTheEmptiedStore()
    {
        // Arrange - the map showed a station, then the support page deleted the rows
        // behind it without any packet being stored, so only DataCleared can tell
        // the layer to redraw.
        Guid portId = Guid.NewGuid();
        ConfigureVisiblePort(portId, ownCallsign: "N0CALL");
        Dictionary<string, PacketRecord> positions = new() { ["K0AAA"] = PositionRecord("K0AAA", portId) };
        _queryService.GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(positions));
        ILocalDataMaintenanceService maintenance = Substitute.For<ILocalDataMaintenanceService>();
        ReceivedBeaconsMapLayerService service = CreateService(maintenance);
        _storageService.PacketStored += Raise.Event();
        Assert.Contains(Features(service), feature => feature["Callsign"] as string == "K0AAA");

        foreach (LocalDataCategory category in new[]
        {
            LocalDataCategory.PacketHistory,
            LocalDataCategory.Messages,
            LocalDataCategory.PendingOutbound,
            LocalDataCategory.AllData
        })
        {
            // Restore the markers, then empty the store and announce the clear.
            _queryService.GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(positions));
            _storageService.PacketStored += Raise.Event();
            Assert.Contains(Features(service), feature => feature["Callsign"] as string == "K0AAA");

            _queryService.GetMostRecentPositionPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(
                    new Dictionary<string, PacketRecord>()));

            // Act
            maintenance.DataCleared += Raise.Event<EventHandler<LocalDataClearResult>>(
                maintenance,
                new LocalDataClearResult(category, 1));
            await WaitUntilAsync(() => Features(service).Count == 0);

            // Assert
            Assert.Empty(Features(service));
        }

        service.Dispose();
    }

    [Theory]
    [InlineData(LocalDataCategory.OfflineMapTiles)]
    [InlineData(LocalDataCategory.Diagnostics)]
    public async Task DataCleared_ForCategoriesThatDoNotBackTheMarkers_DoesNotRebuildTheLayer(
        LocalDataCategory category)
    {
        ConfigureVisiblePort(Guid.NewGuid(), ownCallsign: "N0CALL");
        ILocalDataMaintenanceService maintenance = Substitute.For<ILocalDataMaintenanceService>();
        ReceivedBeaconsMapLayerService service = CreateService(maintenance);
        _queryService.ClearReceivedCalls();

        maintenance.DataCleared += Raise.Event<EventHandler<LocalDataClearResult>>(
            maintenance,
            new LocalDataClearResult(category, 5));
        await Task.Delay(100, TestContext.Current.CancellationToken);

        await _queryService.DidNotReceive().GetMostRecentPositionPacketsAsync(
            Arg.Any<int>(),
            Arg.Any<DateTimeOffset?>(),
            Arg.Any<CancellationToken>());

        service.Dispose();
    }

    [Fact]
    public async Task Dispose_StopsReactingToDataCleared()
    {
        ConfigureVisiblePort(Guid.NewGuid(), ownCallsign: "N0CALL");
        ILocalDataMaintenanceService maintenance = Substitute.For<ILocalDataMaintenanceService>();
        ReceivedBeaconsMapLayerService service = CreateService(maintenance);
        service.Dispose();
        _queryService.ClearReceivedCalls();

        maintenance.DataCleared += Raise.Event<EventHandler<LocalDataClearResult>>(
            maintenance,
            new LocalDataClearResult(LocalDataCategory.PacketHistory, 1));
        await Task.Delay(100, TestContext.Current.CancellationToken);

        await _queryService.DidNotReceive().GetMostRecentPositionPacketsAsync(
            Arg.Any<int>(),
            Arg.Any<DateTimeOffset?>(),
            Arg.Any<CancellationToken>());
    }

    private void ConfigureVisiblePort(Guid portId, string ownCallsign)
    {
        _filterService.GetVisiblePortIds().Returns([portId]);
        _configurationService.Current.Returns(new AppSettings
        {
            Aprs = new AprsSettings { Callsign = ownCallsign }
        });
    }

    private static PacketRecord ObjectRecord(string name, Guid portId) => new()
    {
        SourceBase = "K0OTH",
        SourceSsid = AprsSsid.PrimaryStation,
        DestinationBase = "APRS",
        DestinationSsid = AprsSsid.PrimaryStation,
        Timestamp = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc),
        PortId = portId,
        PacketType = "Object",
        RawInfo = ";",
        IsOutbound = false,
        Object = new ObjectDataRecord
        {
            Name = name,
            IsLive = true,
            Location = new Coordinate(37.758333, -121.991667),
            SymbolTable = SymbolTable.Primary,
            SymbolCode = SymbolCode.HyphenMinus
        }
    };

    private static PacketRecord PositionRecord(string callsign, Guid portId) => new()
    {
        SourceBase = callsign,
        SourceSsid = AprsSsid.PrimaryStation,
        DestinationBase = "APRS",
        DestinationSsid = AprsSsid.PrimaryStation,
        Timestamp = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc),
        PortId = portId,
        PacketType = "Position",
        RawInfo = "!3745.50N/12159.50W-",
        IsOutbound = false,
        Position = new PositionDataRecord
        {
            Location = new Coordinate(37.758333, -121.991667),
            SymbolTable = SymbolTable.Primary,
            SymbolCode = SymbolCode.HyphenMinus
        }
    };

    private static List<IFeature> Features(IReceivedBeaconsMapLayerService service) =>
        [.. service.BeaconsLayer.GetFeatures(new MRect(-1e9, -1e9, 1e9, 1e9), 1)];

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _converter.Dispose();
    }

    private ReceivedBeaconsMapLayerService CreateService(ILocalDataMaintenanceService? maintenanceService = null)
    {
        _queryService.GetMostRecentObjectsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>([]));
        _queryService.GetMostRecentItemsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>([]));
        _queryService.GetPositionTrailPointsAsync(
                Arg.Any<DateTimeOffset?>(),
                Arg.Any<int>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PositionTrailPoint>>([]));
        return new ReceivedBeaconsMapLayerService(
            Substitute.For<IPortService>(),
            _queryService,
            _storageService,
            maintenanceService ?? Substitute.For<ILocalDataMaintenanceService>(),
            _configurationService,
            _filterService,
            _converter,
            SynchronousUiDispatcher.Instance,
            NullLogger<ReceivedBeaconsMapLayerService>.Instance);
    }
}
