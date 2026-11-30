// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Configuration.Settings;
using AetherAprs.Data;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Maintenance;
using AetherAprs.Data.Mappers;
using AetherAprs.Data.Packets;
using AetherAprs.Imaging;
using AetherAprs.Models.Aprs;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Diagnostics;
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

namespace AetherAprs.Tests.Integration;

/// <summary>
/// Wires the real SQLite store, the real query service, the real maintenance
/// service and the real map layer together, so a screen that keeps showing rows the
/// database no longer holds is caught here and not on a device. Unit tests with
/// substituted services cannot see that class of bug: each side behaves correctly
/// against its own fake.
/// </summary>
public sealed class ClearLocalDataIntegrationTests : IAsyncDisposable
{
    private static readonly DateTime Now = new(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid PortId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private readonly TempAppDatabase _database;
    private readonly SqliteRuntimeWriter _writer;
    private readonly SqliteRuntimeReader _reader;
    private readonly PacketQueryService _queryService;
    private readonly LocalDataMaintenanceService _maintenance;
    private readonly IPacketStorageService _storageService = Substitute.For<IPacketStorageService>();
    private readonly IPacketViewFilterService _filterService = Substitute.For<IPacketViewFilterService>();
    private readonly IConfigurationService _configurationService = Substitute.For<IConfigurationService>();
    private readonly AprsSymbolMapConverter _converter;
    private readonly ReceivedBeaconsMapLayerService _mapLayer;

    public ClearLocalDataIntegrationTests()
    {
        _database = TempAppDatabase.CreateEmpty();
        using (AppDbContext context = _database.CreateContext())
        {
            context.Database.EnsureCreated();
        }

        _writer = new SqliteRuntimeWriter(_database.Factory);
        _reader = new SqliteRuntimeReader(_database.Factory);
        _queryService = new PacketQueryService(_reader, NullLogger<PacketQueryService>.Instance);
        _maintenance = new LocalDataMaintenanceService(
            _writer,
            new BoundedDiagnosticEventStore(),
            NullLogger<LocalDataMaintenanceService>.Instance);

        IAprsSymbolBitmapProvider bitmapProvider = Substitute.For<IAprsSymbolBitmapProvider>();
        bitmapProvider.GetSymbolBitmap(Arg.Any<Symbol>()).Returns(new SKBitmap(32, 32));
        _converter = new AprsSymbolMapConverter(bitmapProvider);
        _configurationService.Current.Returns(new AppSettings
        {
            Aprs = new AprsSettings { Callsign = "N0CALL" }
        });
        _filterService.GetVisiblePortIds().Returns([PortId]);

        _mapLayer = new ReceivedBeaconsMapLayerService(
            Substitute.For<IPortService>(),
            _queryService,
            _storageService,
            _maintenance,
            _configurationService,
            _filterService,
            _converter,
            SynchronousUiDispatcher.Instance,
            NullLogger<ReceivedBeaconsMapLayerService>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        _mapLayer.Dispose();
        _converter.Dispose();
        _queryService.Dispose();
        await _writer.DisposeAsync().ConfigureAwait(false);
        _database.Dispose();
    }

    [Fact]
    public async Task ClearPacketHistory_EmptiesTheMapMarkersThatThePacketsCameFrom()
    {
        await SeedPositionsAsync("K0AAA", "K0BBB");
        _storageService.PacketStored += Raise.Event();
        await WaitUntilAsync(() => Markers().Count == 2);
        Assert.Equal(["K0AAA", "K0BBB"], Markers());

        await _maintenance.ClearPacketHistoryAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Markers().Count == 0);

        Assert.Empty(Markers());
    }

    [Fact]
    public async Task ClearAllData_EmptiesTheMapMarkers()
    {
        await SeedPositionsAsync("K0AAA");
        _storageService.PacketStored += Raise.Event();
        await WaitUntilAsync(() => Markers().Count == 1);

        await _maintenance.ClearAllDataAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Markers().Count == 0);

        Assert.Empty(Markers());
    }

    [Fact]
    public async Task ClearOfflineMapTiles_LeavesTheMapMarkersAlone()
    {
        await SeedPositionsAsync("K0AAA");
        _storageService.PacketStored += Raise.Event();
        await WaitUntilAsync(() => Markers().Count == 1);

        await _maintenance.ClearOfflineMapTilesAsync(TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(["K0AAA"], Markers());
    }

    private List<string> Markers() =>
    [
        .. _mapLayer.BeaconsLayer.GetFeatures(new MRect(-1e9, -1e9, 1e9, 1e9), 1)
            .Where(feature => feature["Callsign"] as string is not null)
            .Select(feature => (string)feature["Callsign"]!)
            .Order(StringComparer.Ordinal)
    ];

    private async Task SeedPositionsAsync(params string[] callsigns)
    {
        await using AppDbContext context = _database.CreateContext();
        context.Packets.AddRange(callsigns.Select(callsign => new PacketRecord
        {
            SourceBase = callsign,
            SourceSsid = AprsSsid.PrimaryStation,
            DestinationBase = "APRS",
            DestinationSsid = AprsSsid.PrimaryStation,
            Timestamp = Now,
            PortId = PortId,
            PacketType = PacketTypes.Position,
            RawInfo = "!3745.50N/12159.50W-",
            IsOutbound = false,
            Position = new PositionDataRecord
            {
                Location = new Coordinate(37.758333, -121.991667),
                SymbolTable = SymbolTable.Primary,
                SymbolCode = SymbolCode.HyphenMinus
            }
        }));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }
}
