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
using AetherAprs.Configuration.Settings;
using AetherAprs.Data.Entities;
using AetherAprs.Factories.ViewModels;
using AetherAprs.Models.Aprs;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Location;
using AetherAprs.Services.Objects;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Services.UI;
using AetherAprs.Tests.Helpers;
using AetherAprs.ViewModels.Pages;

using Geo;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.ViewModels.Pages;

public class PacketsViewModelTests : TestFixtureBase
{
    private readonly IPacketQueryService _packetQueryService;
    private readonly IPacketStorageService _packetStorageService;
    private readonly INavigationService _navigationService;
    private readonly IPacketDetailsViewModelFactory _packetDetailsFactory;
    private readonly IObjectDetailsViewModelFactory _objectDetailsFactory;
    private readonly IConfigurationService _configurationService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly ILogger<PacketsViewModel> _logger;
    private readonly List<PacketRecord> _storedPackets;
    private IPacketViewFilterService _filterService = null!;

    public PacketsViewModelTests()
    {
        _packetQueryService = Substitute.For<IPacketQueryService>();
        _packetStorageService = Substitute.For<IPacketStorageService>();
        _navigationService = Substitute.For<INavigationService>();
        _packetDetailsFactory = Substitute.For<IPacketDetailsViewModelFactory>();
        _objectDetailsFactory = Substitute.For<IObjectDetailsViewModelFactory>();
        _configurationService = Substitute.For<IConfigurationService>();
        _uiDispatcher = new SynchronousUiDispatcher();
        _logger = Substitute.For<ILogger<PacketsViewModel>>();

        // Setup configuration service with default settings
        AppSettings appSettings = new()
        {
            Aprs = new AprsSettings
            {
                DisplayTimeRange = PacketDisplayTimeRange.LastDay,
                CustomDisplayTimeRangeHours = 12
            }
        };
        _configurationService.Current.Returns(appSettings);

        _storedPackets = [];
        _packetQueryService.GetMostRecentPacketsAsync(
                Arg.Any<int>(),
                Arg.Any<DateTimeOffset?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                // The real store applies the filter; the substitute does too, so a test
                // that narrows the page sees what the database would have returned.
                string? filter = callInfo.ArgAt<string?>(2);
                Dictionary<string, PacketRecord> packets = _storedPackets
                    .Where(record => filter is null
                        || record.Source.Text.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(record => record.Source.Text, record => record);
                return Task.FromResult<IReadOnlyDictionary<string, PacketRecord>>(packets);
            });

        // Object/item queries return empty by default; individual tests seed these.
        _packetQueryService.GetMostRecentObjectsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>([]));
        _packetQueryService.GetMostRecentItemsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>([]));
    }

    [Fact]
    public async Task Constructor_InitializesProperties()
    {
        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Assert
        Assert.Equal(AetherAprs.Localization.Strings.Get("Packets"), viewModel.Title);
        Assert.NotNull(viewModel.Packets);
        Assert.False(viewModel.IsLoading);

        viewModel.Dispose();
    }

    [Fact]
    public async Task Constructor_LoadsPacketsFromDatabase()
    {
        // Arrange
        PacketRecord record = new()
        {
            Id = 1,
            SourceBase = "N0CALL",
            SourceSsid = AprsSsid.AdditionalStation1,
            PacketType = "Position",
            RawInfo = "Test info",
            Timestamp = DateTime.UtcNow,
            PortId = Guid.NewGuid(),
            Position = new PositionDataRecord
            {
                Location = new Coordinate(45.5231, -122.6765),
                SymbolTable = SymbolTable.Primary,
                SymbolCode = SymbolCode.LatinCapitalLetterA
            }
        };
        _storedPackets.Add(record);

        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Assert
        PacketSummary item = Assert.Single(viewModel.Packets);
        PacketSummary summary = item;
        Assert.Equal("N0CALL-1", summary.Source);
        Assert.Equal("Position", summary.PacketType);

        viewModel.Dispose();
    }

    [Fact]
    public async Task Constructor_SubscribesToPacketStored()
    {
        // Arrange
        PacketsViewModel viewModel = await CreateViewModelAsync();
        int initialCount = viewModel.Packets.Count;

        PacketRecord record = new()
        {
            Id = 2,
            SourceBase = "K0OTH",
            SourceSsid = AprsSsid.AdditionalStation1,
            PacketType = "Message",
            RawInfo = "Test message",
            Timestamp = DateTime.UtcNow,
            PortId = Guid.NewGuid()
        };
        _storedPackets.Add(record);

        // Act - Trigger packet stored event
        _packetStorageService.PacketStored += Raise.EventWith(EventArgs.Empty);

        // Wait for the update to process - poll with timeout since ViewModel uses Dispatcher.UIThread.Post
        TimeSpan timeout = TimeSpan.FromSeconds(3);
        Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        while (viewModel.Packets.Count == initialCount && sw.Elapsed < timeout)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        // Assert - Packets collection was updated with the new packet
        Assert.Equal(initialCount + 1, viewModel.Packets.Count);
        Assert.Contains(viewModel.Packets, p => p.Source == "K0OTH-1");

        viewModel.Dispose();
    }

    [Fact]
    public async Task LoadPacketsAsync_LoadsPositionPacket()
    {
        // Arrange
        PacketRecord record = new()
        {
            Id = 1,
            SourceBase = "N0CALL",
            SourceSsid = AprsSsid.AdditionalStation1,
            PacketType = "Position",
            RawInfo = "Position info",
            Timestamp = DateTime.UtcNow,
            PortId = Guid.NewGuid(),
            Position = new PositionDataRecord
            {
                Location = new Coordinate(45.5231, -122.6765),
                SymbolTable = SymbolTable.Primary,
                SymbolCode = SymbolCode.LatinCapitalLetterA
            }
        };
        _storedPackets.Add(record);

        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Assert
        PacketSummary item = Assert.Single(viewModel.Packets);
        PacketSummary summary = item;
        Assert.Equal("N0CALL-1", summary.Source);
        Assert.Equal("Position", summary.PacketType);
        Assert.Contains("45", summary.Preview);
        Assert.Contains("122", summary.Preview);

        viewModel.Dispose();
    }

    [Fact]
    public async Task LoadPacketsAsync_LoadsMessagePacket()
    {
        // Arrange
        PacketRecord record = new()
        {
            Id = 1,
            SourceBase = "N0CALL",
            SourceSsid = AprsSsid.AdditionalStation1,
            PacketType = "Message",
            RawInfo = "Message info",
            Timestamp = DateTime.UtcNow,
            PortId = Guid.NewGuid(),
            Message = new MessageDataRecord
            {
                AddresseeBase = "K0OTH",
                AddresseeSsid = AprsSsid.PrimaryStation,
                Text = "Hello from N0CALL"
            }
        };
        _storedPackets.Add(record);

        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Assert
        PacketSummary item = Assert.Single(viewModel.Packets);
        PacketSummary summary = item;
        Assert.Equal("N0CALL-1", summary.Source);
        Assert.Equal("Message", summary.PacketType);
        Assert.Contains("K0OTH", summary.Preview);
        Assert.Contains("Hello from N0CALL", summary.Preview);

        viewModel.Dispose();
    }

    [Fact]
    public async Task LoadPacketsAsync_LoadsStatusPacket()
    {
        // Arrange
        PacketRecord record = new()
        {
            Id = 1,
            SourceBase = "N0CALL",
            SourceSsid = AprsSsid.AdditionalStation1,
            PacketType = "Status",
            RawInfo = "Status info",
            Timestamp = DateTime.UtcNow,
            PortId = Guid.NewGuid(),
            Status = new StatusDataRecord
            {
                Text = "Testing status packet"
            }
        };
        _storedPackets.Add(record);

        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Assert
        PacketSummary item = Assert.Single(viewModel.Packets);
        PacketSummary summary = item;
        Assert.Equal("N0CALL-1", summary.Source);
        Assert.Equal("Status", summary.PacketType);
        Assert.Equal("Testing status packet", summary.Preview);

        viewModel.Dispose();
    }

    [Fact]
    public async Task LoadPacketsAsync_LoadsWeatherPacket()
    {
        // Arrange
        PacketRecord record = new()
        {
            Id = 1,
            SourceBase = "N0CALL",
            SourceSsid = AprsSsid.AdditionalStation1,
            PacketType = "Weather",
            RawInfo = "Weather info",
            Timestamp = DateTime.UtcNow,
            PortId = Guid.NewGuid(),
            Weather = new WeatherDataRecord
            {
                Temperature = 72.0
            }
        };
        _storedPackets.Add(record);

        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Assert
        PacketSummary item = Assert.Single(viewModel.Packets);
        PacketSummary summary = item;
        Assert.Equal("N0CALL-1", summary.Source);
        Assert.Equal("Weather", summary.PacketType);
        Assert.Contains("72", summary.Preview);

        viewModel.Dispose();
    }

    [Fact]
    public async Task LoadPacketsAsync_IncludesObjectsAndItems()
    {
        // Arrange - a station packet plus an object and an item report.
        _storedPackets.Add(new PacketRecord
        {
            Id = 1,
            SourceBase = "N0CALL",
            SourceSsid = AprsSsid.AdditionalStation1,
            PacketType = "Position",
            RawInfo = "Station",
            Timestamp = DateTime.UtcNow,
            PortId = Guid.NewGuid(),
            Position = new PositionDataRecord
            {
                Location = new Coordinate(45.5, -122.5),
                SymbolTable = SymbolTable.Primary,
                SymbolCode = SymbolCode.LatinCapitalLetterA
            }
        });

        _packetQueryService.GetMostRecentObjectsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>(
            [
                new PacketRecord
                {
                    Id = 2,
                    SourceBase = "N0CALL",
                    SourceSsid = AprsSsid.AdditionalStation1,
                    PacketType = "Object",
                    RawInfo = "Object",
                    Timestamp = DateTime.UtcNow,
                    PortId = Guid.NewGuid(),
                    Object = new ObjectDataRecord
                    {
                        Name = "CMA1",
                        IsLive = true,
                        Location = new Coordinate(46.5, -123.5),
                        SymbolTable = SymbolTable.Primary,
                        SymbolCode = SymbolCode.LatinCapitalLetterA,
                        Comment = "Shelter"
                    }
                }
            ]));

        _packetQueryService.GetMostRecentItemsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PacketRecord>>(
            [
                new PacketRecord
                {
                    Id = 3,
                    SourceBase = "N0CALL",
                    SourceSsid = AprsSsid.AdditionalStation1,
                    PacketType = "Item",
                    RawInfo = "Item",
                    Timestamp = DateTime.UtcNow,
                    PortId = Guid.NewGuid(),
                    Item = new ItemDataRecord
                    {
                        Name = "ITEM1",
                        IsLive = true,
                        Location = new Coordinate(47.5, -124.5),
                        SymbolTable = SymbolTable.Primary,
                        SymbolCode = SymbolCode.LatinCapitalLetterA
                    }
                }
            ]));

        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Assert - station, object, and item all appear, newest first.
        Assert.Equal(3, viewModel.Packets.Count);
        Assert.Contains(viewModel.Packets, p => p.Source == "N0CALL-1" && !p.IsObject);
        Assert.Contains(viewModel.Packets, p => p.Source == "CMA1" && p.IsObject);
        Assert.Contains(viewModel.Packets, p => p.Source == "ITEM1" && p.IsObject);

        viewModel.Dispose();
    }

    [Fact]
    public async Task SearchQuery_SendsTheFilterToTheStoreAndShowsWhatItReturns()
    {
        // Arrange: the store decides what a filter matches, so the page must show the
        // rows the query returns for that text rather than re-filter a loaded window.
        _storedPackets.Add(CreatePositionPacket(1, "N0CALL", AprsSsid.AdditionalStation1));
        _storedPackets.Add(CreatePositionPacket(2, "WX0TST", AprsSsid.PrimaryStation));

        PacketsViewModel viewModel = await CreateViewModelAsync();
        Assert.Equal(2, viewModel.Packets.Count);

        // Act
        viewModel.SearchQuery = "tst";
        await viewModel.PendingReload!;

        // Assert
        PacketSummary only = Assert.Single(viewModel.Packets);
        Assert.Equal("WX0TST", only.Source);

        // The store was asked for the text as typed; matching itself is its job.
        await _packetQueryService.Received(1).GetMostRecentPacketsAsync(
            Arg.Any<int>(),
            Arg.Any<DateTimeOffset?>(),
            "tst",
            Arg.Any<CancellationToken>());

        viewModel.Dispose();
    }

    [Fact]
    public async Task SearchQuery_IsSharedWithTheMapThroughTheFilterService()
    {
        // Arrange
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Act
        viewModel.SearchQuery = "CS7";

        // Assert: the map rebuilds from the same filter text, so what is typed here
        // narrows the map as well.
        Assert.Equal("CS7", _filterService.FilterText);
        Assert.Equal("CS7", viewModel.SearchQuery);

        viewModel.Dispose();
    }

    [Fact]
    public async Task SearchAllHistory_UsesTheDisplayRangeUntilTheToggleIsOn()
    {
        // Arrange
        PacketsViewModel viewModel = await CreateViewModelAsync();
        _filterService.SearchAllHistory = false;
        _packetQueryService.ClearReceivedCalls();
        viewModel.SearchQuery = "K0";

        // Act: with the toggle off, the store is asked for the display window.
        await viewModel.PendingReload!;

        // Assert
        await _packetQueryService.Received(1).GetMostRecentPacketsAsync(
            Arg.Any<int>(),
            Arg.Is<DateTimeOffset?>(cutoff => cutoff != null),
            "K0",
            Arg.Any<CancellationToken>());

        // Act: turning the toggle on drops the window while a filter is present.
        _packetQueryService.ClearReceivedCalls();
        viewModel.SearchAllHistory = true;
        await viewModel.PendingReload!;

        // Assert
        await _packetQueryService.Received(1).GetMostRecentPacketsAsync(
            Arg.Any<int>(),
            Arg.Is<DateTimeOffset?>(cutoff => cutoff == null),
            "K0",
            Arg.Any<CancellationToken>());
        Assert.True(_filterService.SearchAllHistory);

        viewModel.Dispose();
    }

    [Fact]
    public async Task SearchAllHistory_WithNoFilter_KeepsTheDisplayRange()
    {
        // Arrange: searching all history is about finding something, so it must not
        // silently turn the unfiltered page into an all-time listing.
        PacketsViewModel viewModel = await CreateViewModelAsync();
        _packetQueryService.ClearReceivedCalls();

        // Act
        viewModel.SearchAllHistory = true;
        await viewModel.PendingReload!;

        // Assert
        await _packetQueryService.Received(1).GetMostRecentPacketsAsync(
            Arg.Any<int>(),
            Arg.Is<DateTimeOffset?>(cutoff => cutoff != null),
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());

        Assert.True(_filterService.SearchAllHistory);

        viewModel.Dispose();
    }

    [Fact]
    public async Task SearchQuery_WhenTheStoreFindsNothing_ShowsTheNoMatchesEmptyState()
    {
        // Arrange
        _storedPackets.Add(CreatePositionPacket(1, "N0CALL", AprsSsid.PrimaryStation));
        PacketsViewModel viewModel = await CreateViewModelAsync();
        Assert.True(viewModel.HasAnyPackets);

        // Act
        viewModel.SearchQuery = "ZZZZ";
        await viewModel.PendingReload!;

        // Assert
        Assert.Empty(viewModel.Packets);
        Assert.True(viewModel.HasNoVisiblePackets);

        viewModel.Dispose();
    }

    [Fact]
    public async Task SearchQuery_Cleared_RestoresTheWholeWindow()
    {
        // Arrange
        _storedPackets.Add(CreatePositionPacket(1, "N0CALL", AprsSsid.PrimaryStation));
        PacketsViewModel viewModel = await CreateViewModelAsync();
        viewModel.SearchQuery = "ZZZZ";
        await viewModel.PendingReload!;
        Assert.Empty(viewModel.Packets);

        // Act
        viewModel.SearchQuery = string.Empty;
        await viewModel.PendingReload!;

        // Assert
        Assert.NotEmpty(viewModel.Packets);
        Assert.False(viewModel.HasNoVisiblePackets);

        viewModel.Dispose();
    }

    [Fact]
    public async Task OpenPacketDetailsCommand_ObjectNavigatesToObjectDetails()
    {
        // Arrange
        PacketsViewModel viewModel = await CreateViewModelAsync();

        PacketSummary summary = new()
        {
            Source = "CMA1",
            PacketType = "Object",
            ReceivedAt = DateTimeOffset.UtcNow,
            Preview = "Test",
            IsObject = true
        };

        ObjectDetailsViewModel objectDetailsVm = Substitute.For<ObjectDetailsViewModel>(
            _packetQueryService,
            Substitute.For<ILogger<ObjectDetailsViewModel>>());

        _objectDetailsFactory.Create("CMA1").Returns(objectDetailsVm);

        // Act
        viewModel.OpenPacketDetailsCommand.Execute(summary);

        // Assert
        _objectDetailsFactory.Received(1).Create("CMA1");
        _navigationService.Received(1).NavigateTo(objectDetailsVm);
        _packetDetailsFactory.DidNotReceiveWithAnyArgs().Create(default!);

        viewModel.Dispose();
    }

    [Fact]
    public async Task LoadPacketsAsync_SortsPacketsByMostRecentFirst()
    {
        // Arrange
        DateTime now = DateTime.UtcNow;

        _storedPackets.Add(new PacketRecord
        {
            Id = 1,
            SourceBase = "N0CALL",
            SourceSsid = AprsSsid.AdditionalStation1,
            PacketType = "Position",
            RawInfo = "Info 1",
            Timestamp = now.AddMinutes(-10), // Older
            PortId = Guid.NewGuid(),
            Position = new PositionDataRecord
            {
                Location = new Coordinate(45.5, -122.5),
                SymbolTable = SymbolTable.Primary,
                SymbolCode = SymbolCode.LatinCapitalLetterA
            }
        });

        _storedPackets.Add(new PacketRecord
        {
            Id = 2,
            SourceBase = "K0OTH",
            SourceSsid = AprsSsid.AdditionalStation2,
            PacketType = "Position",
            RawInfo = "Info 2",
            Timestamp = now, // Newer
            PortId = Guid.NewGuid(),
            Position = new PositionDataRecord
            {
                Location = new Coordinate(46.5, -123.5),
                SymbolTable = SymbolTable.Primary,
                SymbolCode = SymbolCode.LatinCapitalLetterA
            }
        });

        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Assert - Most recent first
        Assert.Equal(2, viewModel.Packets.Count);
        Assert.Equal("K0OTH-2", viewModel.Packets[0].Source); // Newer packet first
        Assert.Equal("N0CALL-1", viewModel.Packets[1].Source);

        viewModel.Dispose();
    }

    [Fact]
    public async Task LoadPacketsAsync_LimitsInitialPageToPageSize()
    {
        // Arrange - Add 150 packets
        for (int i = 0; i < 150; i++)
        {
            string callsign = $"CAL{i:D3}";
            _storedPackets.Add(new PacketRecord
            {
                Id = i + 1,
                SourceBase = callsign,
                SourceSsid = AprsSsid.AdditionalStation1,
                PacketType = "Position",
                RawInfo = $"Info {i}",
                Timestamp = DateTime.UtcNow.AddMinutes(-i),
                PortId = Guid.NewGuid(),
                Position = new PositionDataRecord
                {
                    Location = new Coordinate(45.5, -122.5),
                    SymbolTable = SymbolTable.Primary,
                    SymbolCode = SymbolCode.LatinCapitalLetterA
                }
            });
        }

        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Assert - Only the first page is displayed until the user scrolls.
        Assert.Equal(50, viewModel.Packets.Count);
        Assert.True(viewModel.HasMore);

        viewModel.Dispose();
    }

    [Fact]
    public async Task LoadMoreCommand_AppendsNextPage()
    {
        // Arrange - Add 120 packets (three pages of 50, then 20)
        for (int i = 0; i < 120; i++)
        {
            string callsign = $"CAL{i:D3}";
            _storedPackets.Add(new PacketRecord
            {
                Id = i + 1,
                SourceBase = callsign,
                SourceSsid = AprsSsid.AdditionalStation1,
                PacketType = "Position",
                RawInfo = $"Info {i}",
                Timestamp = DateTime.UtcNow.AddMinutes(-i),
                PortId = Guid.NewGuid(),
                Position = new PositionDataRecord
                {
                    Location = new Coordinate(45.5, -122.5),
                    SymbolTable = SymbolTable.Primary,
                    SymbolCode = SymbolCode.LatinCapitalLetterA
                }
            });
        }

        // Act
        PacketsViewModel viewModel = await CreateViewModelAsync();
        Assert.Equal(50, viewModel.Packets.Count);

        viewModel.LoadMoreCommand.Execute(null);
        Assert.Equal(100, viewModel.Packets.Count);
        Assert.True(viewModel.HasMore);

        viewModel.LoadMoreCommand.Execute(null);
        Assert.Equal(120, viewModel.Packets.Count);
        Assert.False(viewModel.HasMore);

        // Additional load-more calls are no-ops.
        viewModel.LoadMoreCommand.Execute(null);
        Assert.Equal(120, viewModel.Packets.Count);

        viewModel.Dispose();
    }

    [Fact]
    public async Task OpenPacketDetailsCommand_NavigatesToPacketDetails()
    {
        // Arrange
        PacketsViewModel viewModel = await CreateViewModelAsync();

        PacketSummary summary = new()
        {
            Source = "N0CALL-1",
            PacketType = "Position",
            ReceivedAt = DateTimeOffset.UtcNow,
            Preview = "Test preview"
        };

        PacketDetailsViewModel detailsVm = Substitute.For<PacketDetailsViewModel>(
            _packetQueryService,
            _navigationService,
            Substitute.For<IConversationViewModelFactory>(),
            Substitute.For<ILocationCoordinator>(),
            Substitute.For<ICompassService>(),
            Substitute.For<IPortService>(),
            SynchronousUiDispatcher.Instance,
            Substitute.For<ILogger<PacketDetailsViewModel>>());

        _packetDetailsFactory.Create("N0CALL-1").Returns(detailsVm);

        // Act
        viewModel.OpenPacketDetailsCommand.Execute(summary);

        // Assert
        _packetDetailsFactory.Received(1).Create("N0CALL-1");
        _navigationService.Received(1).NavigateTo(detailsVm);

        viewModel.Dispose();
    }

    [Fact]
    public async Task OpenPacketDetailsCommand_WithNullSummary_DoesNotNavigate()
    {
        // Arrange
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Act
        viewModel.OpenPacketDetailsCommand.Execute(null);

        // Assert
        _packetDetailsFactory.DidNotReceiveWithAnyArgs().Create(default!);
        _navigationService.DidNotReceiveWithAnyArgs().NavigateTo(default!);

        viewModel.Dispose();
    }

    [Fact]
    public async Task Dispose_CleansUpResourcesAndUnsubscribes()
    {
        // Arrange
        PacketsViewModel viewModel = await CreateViewModelAsync();

        // Act
        viewModel.Dispose();

        // Trigger packet stored after disposal
        PacketRecord record = new()
        {
            Id = 999,
            SourceBase = "N0CALL",
            SourceSsid = AprsSsid.SecondaryMobile,
            PacketType = "Position",
            RawInfo = "Info",
            Timestamp = DateTime.UtcNow,
            PortId = Guid.NewGuid()
        };

        // Add to stored packets so query service returns it
        int initialCount = viewModel.Packets.Count;
        _storedPackets.Add(record);

        // Raise PacketStored event - should be ignored after disposal
        _packetStorageService.PacketStored += Raise.EventWith(EventArgs.Empty);

        // Wait for any potential async processing
        await Task.Delay(50, TestContext.Current.CancellationToken);

        // Assert - ViewModel should not have loaded the new packet
        Assert.Equal(initialCount, viewModel.Packets.Count);

        // Assert - Second dispose should not throw
        viewModel.Dispose();
    }

    [Fact]
    public async Task PacketStoredBurst_CoalescesIntoOneReload()
    {
        // Arrange
        PacketsViewModel viewModel = await CreateViewModelAsync();
        _packetQueryService.ClearReceivedCalls();

        // Act - the storage worker raises one event per stored packet
        for (int index = 0; index < 5; index++)
        {
            _packetStorageService.PacketStored += Raise.EventWith(EventArgs.Empty);
        }

        // Wait for the debounced reload to run
        TimeSpan timeout = TimeSpan.FromSeconds(5);
        System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout && _packetQueryService.ReceivedCalls().Any() is false)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }

        // Assert - one burst of stored packets must not queue five database reads
        await _packetQueryService.Received(1)
            .GetMostRecentPacketsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        viewModel.Dispose();
    }

    private static PacketRecord CreatePositionPacket(long id, string sourceBase, AprsSsid sourceSsid) => new()
    {
        Id = id,
        SourceBase = sourceBase,
        SourceSsid = sourceSsid,
        DestinationBase = "APRS",
        DestinationSsid = AprsSsid.PrimaryStation,
        PacketType = "Position",
        RawInfo = "!3745.50N/12159.50W-",
        Timestamp = DateTime.UtcNow,
        PortId = Guid.NewGuid(),
        Position = new PositionDataRecord
        {
            Location = new Coordinate(45.5, -122.5),
            SymbolTable = SymbolTable.Primary,
            SymbolCode = SymbolCode.LatinCapitalLetterA
        }
    };

    private async Task<PacketsViewModel> CreateViewModelAsync()
    {
        ObjectsViewModel objectsViewModel = new(
            Substitute.For<IObjectService>(),
            _navigationService,
            Substitute.For<IObjectEditorViewModelFactory>(),
            Substitute.For<IConfirmationDialogService>());

        // The real filter service: what the page reads (the display cutoff and the
        // filter text) is exactly what the map reads, so a test that narrows the page
        // must be able to narrow the map through the same object.
        IPortService portService = Substitute.For<IPortService>();
        portService.Ports.Returns([]);
        _filterService = new PacketViewFilterService(_configurationService, portService, new TestClock());

        PacketsViewModel viewModel = new(
            _packetQueryService,
            _packetStorageService,
            _navigationService,
            _packetDetailsFactory,
            _objectDetailsFactory,
            _configurationService,
            _filterService,
            _uiDispatcher,
            _logger,
            objectsViewModel);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);

        return viewModel;
    }
}
