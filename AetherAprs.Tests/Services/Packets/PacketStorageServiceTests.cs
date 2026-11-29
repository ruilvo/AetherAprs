// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration.Settings;
using AetherAprs.Data;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Data.Packets;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Models.Messaging;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Packets;
using AetherAprs.Tests.Helpers;

using Geo;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Services.Packets;

public sealed class PacketStorageServiceTests : IAsyncDisposable
{
    private readonly TempAppDatabase _db;
    private readonly IConfigurationService _configurationService;
    private readonly ILogger<PacketStorageService> _logger;
    private readonly PacketStorageService _service;
    private readonly SqliteRuntimeWriter _writer;
    private AppSettings _appSettings = new();

    public PacketStorageServiceTests()
    {
        _db = TempAppDatabase.CreateEmpty();
        using (AppDbContext db = _db.CreateContext())
        {
            db.Database.EnsureCreated();
        }

        _configurationService = Substitute.For<IConfigurationService>();
        _appSettings = new AppSettings
        {
            Aprs = new AprsSettings { PacketRetentionDays = 30 },
        };
        _configurationService.Current.Returns(_ => _appSettings);

        _logger = NullLogger<PacketStorageService>.Instance;
        _writer = new SqliteRuntimeWriter(_db.Factory);
        _service = new PacketStorageService(_writer, _configurationService, _logger);
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        _db.Dispose();
    }

    [Fact]
    public async Task StorePacketAsync_PositionPacket_SavesWithAllFields()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        PositionPacket packet = new()
        {
            Source = new Callsign("K0OTH", 1),
            Destination = new Callsign("APRS", 0),
            Location = new Coordinate(37.7749, -122.4194),
            Altitude = 150,
            Course = 90,
            Speed = 25,
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.HyphenMinus),
            Comment = "Test position",
            Raw = "K0OTH-1>APRS:=3746.49N/12225.16W-Test position",
            Timestamp = DateTimeOffset.UtcNow
        };

        // Act
        await _service.StorePacketAsync(packet, portId, isOutbound: false, TestContext.Current.CancellationToken);

        // Assert
        await using AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        PacketRecord? stored = await db.Packets
            .Include(p => p.Position)
            .FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(stored);
        Assert.Equal("K0OTH", stored.SourceBase);
        Assert.Equal(AprsSsid.AdditionalStation1, stored.SourceSsid);
        Assert.Equal("APRS", stored.DestinationBase);
        Assert.Equal(AprsSsid.PrimaryStation, stored.DestinationSsid);
        Assert.Equal(PacketTypes.Position, stored.PacketType);
        Assert.Equal(portId, stored.PortId);
        Assert.False(stored.IsOutbound);

        Assert.NotNull(stored.Position);
        Assert.Equal(37.7749, stored.Position.Location.Latitude, precision: 4);
        Assert.Equal(-122.4194, stored.Position.Location.Longitude, precision: 4);
        Assert.Equal(150, stored.Position.Altitude);
        Assert.Equal(90, stored.Position.Course);
        Assert.Equal(25, stored.Position.Speed);
        Assert.Equal(SymbolTable.Primary, stored.Position.SymbolTable);
        Assert.Equal(SymbolCode.HyphenMinus, stored.Position.SymbolCode);
        Assert.Equal("Test position", stored.Position.Comment);
    }

    [Fact]
    public async Task StorePacketAsync_MessagePacket_SavesWithDeliveryStatus()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        MessagePacket packet = new()
        {
            Source = new Callsign("CT7ALW", 0),
            Destination = new Callsign("APRS", 0),
            Addressee = AprsAddress.FromCallsign(new Callsign("K0OTH", 1)),
            Text = "Hello world",
            MessageNumber = 1,
            Raw = "CT7ALW>APRS::K0OTH-1  :Hello world{001"
        };

        // Act - store as outbound
        await _service.StorePacketAsync(packet, portId, isOutbound: true, TestContext.Current.CancellationToken);

        // Assert
        await using AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        PacketRecord? stored = await db.Packets
            .Include(p => p.Message)
            .FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(PacketTypes.Message, stored.PacketType);
        Assert.True(stored.IsOutbound);

        Assert.NotNull(stored.Message);
        Assert.Equal("K0OTH", stored.Message.AddresseeBase);
        Assert.Equal(AprsSsid.AdditionalStation1, stored.Message.AddresseeSsid);
        Assert.Equal("Hello world", stored.Message.Text);
        Assert.Equal(1, stored.Message.Number);
        Assert.Equal(MessageDeliveryStatus.Pending, stored.Message.DeliveryStatus);
        Assert.Equal(0, stored.Message.RetryCount);
        Assert.Null(stored.Message.NextRetryTime);
    }

    [Fact]
    public async Task EnsureOutboundMessageAsync_ConcurrentWritersStoreOneLogicalMessage()
    {
        MessagePacket packet = CreateOutboundMessage();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using SqliteRuntimeWriter secondWriter = new(_db.Factory);
        PacketStorageService secondStore = new(secondWriter, _configurationService, _logger);
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task[] first = [.. Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            await start.Task;
            await _service.EnsureOutboundMessageAsync(packet, Guid.NewGuid(), cancellationToken: cancellationToken);
        }, cancellationToken))];
        Task second = Task.Run(async () =>
        {
            await start.Task;
            await secondStore.StorePacketAsync(packet, Guid.NewGuid(), isOutbound: true, cancellationToken);
        }, cancellationToken);
        start.SetResult();
        await Task.WhenAll(first.Append(second));

        await using AppDbContext context = _db.CreateContext();
        PacketRecord row = Assert.Single(await context.Packets.ToListAsync(cancellationToken));
        Assert.Equal(packet.MessageNumber, row.Message!.Number);
        Assert.Equal(MessageDeliveryStatus.Pending, row.Message.DeliveryStatus);
    }

    [Fact]
    public async Task EnsureOutboundMessageAsync_FailedInsertCanBeRetriedWithDurableRetryState()
    {
        MessagePacket packet = CreateOutboundMessage();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AppDbContext context = _db.CreateContext();
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER RejectPacketInsert BEFORE INSERT ON Packets
                BEGIN SELECT RAISE(ABORT, 'simulated write failure'); END;
            """, cancellationToken);
        int notifications = 0;
        _service.PacketStored += (_, _) => notifications++;

        await Assert.ThrowsAsync<DbUpdateException>(
            () => _service.EnsureOutboundMessageAsync(packet, null, cancellationToken: cancellationToken));
        Assert.Empty(await context.Packets.ToListAsync(cancellationToken));
        Assert.Equal(0, notifications);

        await context.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPacketInsert;", cancellationToken);
        DateTimeOffset nextRetry = DateTimeOffset.UtcNow.AddMinutes(1);
        await _service.EnsureOutboundMessageAsync(packet, null, 1, nextRetry, cancellationToken: cancellationToken);
        await _service.EnsureOutboundMessageAsync(packet, null, cancellationToken: cancellationToken);

        PacketRecord row = Assert.Single(await context.Packets.ToListAsync(cancellationToken));
        Assert.Equal(1, row.Message!.RetryCount);
        Assert.Equal(nextRetry.UtcDateTime, row.Message.NextRetryTime);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task MessageQueries_RecoverOldPendingRowsAndHighestOutboundNumberBeyondHistoryLimit()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        MessagePacket pending = CreateOutboundMessage();
        MessagePacket terminal = CreateOutboundMessage(100);
        await _service.EnsureOutboundMessageAsync(pending, null, cancellationToken: cancellationToken);
        await _service.EnsureOutboundMessageAsync(terminal, null, cancellationToken: cancellationToken);
        await _service.UpdateOutboundMessageStatusAsync(terminal.Addressee, 100,
            MessageDeliveryStatus.Acknowledged, 0, null, cancellationToken);
        await _service.StorePacketAsync(CreateOutboundMessage(1), null, cancellationToken: cancellationToken);
        using PacketQueryService query = new(new SqliteRuntimeReader(_db.Factory), NullLogger<PacketQueryService>.Instance);

        IReadOnlyList<PacketRecord> messages = await query.GetMessagePacketsAsync(1, cancellationToken);

        Assert.Equal([1, 42], messages.Select(packet => packet.Message!.Number));
        Assert.Equal(100, await query.GetHighestOutboundMessageNumberAsync(cancellationToken));
    }

    private static MessagePacket CreateOutboundMessage(int number = 42) => new()
    {
        Source = new Callsign("CT7ALW"),
        Destination = new Callsign("APRS"),
        Addressee = AprsAddress.FromCallsign(new Callsign("K0OTH", 1)),
        Text = "Queued message",
        MessageNumber = number
    };

    [Fact]
    public async Task StorePacketAsync_MessagePacketInbound_NoDeliveryStatus()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        MessagePacket packet = new()
        {
            Source = new Callsign("K0OTH", 1),
            Destination = new Callsign("APRS", 0),
            Addressee = AprsAddress.FromCallsign(new Callsign("CT7ALW", 0)),
            Text = "Reply message",
            MessageNumber = 42,
            Raw = "K0OTH-1>APRS::CT7ALW   :Reply message{042"
        };

        // Act - store as inbound
        await _service.StorePacketAsync(packet, portId, isOutbound: false, TestContext.Current.CancellationToken);

        // Assert
        await using AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        PacketRecord? stored = await db.Packets
            .Include(p => p.Message)
            .FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(stored);
        Assert.False(stored.IsOutbound);
        Assert.NotNull(stored.Message);
        Assert.Null(stored.Message.DeliveryStatus);
        Assert.Equal(0, stored.Message.RetryCount);
        Assert.Null(stored.Message.NextRetryTime);
    }

    [Fact]
    public async Task StorePacketAsync_StatusPacket_SavesCorrectly()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        StatusPacket packet = new()
        {
            Source = new Callsign("CT7ALW", 9),
            Destination = new Callsign("APRS", 0),
            Text = "Testing AetherAprs",
            Raw = "CT7ALW-9>APRS:>Testing AetherAprs"
        };

        // Act
        await _service.StorePacketAsync(packet, portId, isOutbound: false, TestContext.Current.CancellationToken);

        // Assert
        await using AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        PacketRecord? stored = await db.Packets
            .Include(p => p.Status)
            .FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(PacketTypes.Status, stored.PacketType);
        Assert.NotNull(stored.Status);
        Assert.Equal("Testing AetherAprs", stored.Status.Text);
    }

    [Fact]
    public async Task StorePacketAsync_WeatherPacket_SavesAllFields()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        WeatherPacket packet = new()
        {
            Source = new Callsign("WX0TST", 0),
            Destination = new Callsign("APWX", 0),
            Temperature = 22.5f,
            WindSpeed = 15,
            WindDirection = 270,
            Humidity = 65,
            Pressure = 1013.25f,
            Rain1h = 2.5f,
            Rain24h = 10.0f,
            Raw = "WX0TEST>APWX:_.../.../...t022...P001p010..."
        };

        // Act
        await _service.StorePacketAsync(packet, portId, isOutbound: false, TestContext.Current.CancellationToken);

        // Assert
        await using AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        PacketRecord? stored = await db.Packets
            .Include(p => p.Weather)
            .FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(PacketTypes.Weather, stored.PacketType);
        Assert.NotNull(stored.Weather);
        Assert.Equal(22.5f, stored.Weather.Temperature);
        Assert.Equal(15, stored.Weather.WindSpeed);
        Assert.Equal(270, stored.Weather.WindDirection);
        Assert.Equal(65, stored.Weather.Humidity);
        Assert.Equal(1013.25f, stored.Weather.Pressure);
        Assert.Equal(2.5f, stored.Weather.RainLastHour);
        Assert.Equal(10.0f, stored.Weather.RainLast24Hours);
    }

    [Fact]
    public async Task StorePacketAsync_UnknownPacket_SavesAsUnknown()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        UnknownPacket packet = new()
        {
            Source = new Callsign("TEST", 0),
            Destination = new Callsign("APRS", 0),
            Raw = "TEST>APRS:?Unknown format"
        };

        // Act
        await _service.StorePacketAsync(packet, portId, isOutbound: false, TestContext.Current.CancellationToken);

        // Assert
        await using AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        PacketRecord? stored = await db.Packets.FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(PacketTypes.Unknown, stored.PacketType);
        Assert.Equal("TEST", stored.SourceBase);
        Assert.Equal("TEST>APRS:?Unknown format", stored.RawInfo);
    }

    [Fact]
    public async Task StorePacketAsync_NullPortId_SavesSuccessfully()
    {
        // Arrange
        PositionPacket packet = new()
        {
            Source = new Callsign("K0OTH", 1),
            Destination = new Callsign("APRS", 0),
            Location = new Coordinate(37.7749, -122.4194),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.HyphenMinus),
            Raw = "K0OTH-1>APRS:=3746.49N/12225.16W-"
        };

        // Act - null portId (synthetic packet or internal generation)
        await _service.StorePacketAsync(packet, portId: null, isOutbound: false, TestContext.Current.CancellationToken);

        // Assert
        await using AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        PacketRecord? stored = await db.Packets.FirstOrDefaultAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(stored);
        Assert.Null(stored.PortId);
    }

    [Fact]
    public async Task StorePacketAsync_RaisesPacketStoredEvent()
    {
        // Arrange
        bool eventRaised = false;
        _service.PacketStored += (sender, e) => eventRaised = true;

        PositionPacket packet = new()
        {
            Source = new Callsign("K0OTH", 1),
            Destination = new Callsign("APRS", 0),
            Location = new Coordinate(37.7749, -122.4194),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.HyphenMinus),
            Raw = "K0OTH-1>APRS:=3746.49N/12225.16W-"
        };

        // Act
        await _service.StorePacketAsync(packet, Guid.NewGuid(), isOutbound: false, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(eventRaised);
    }

    [Fact]
    public async Task StorePacketAsync_ThrowingObserver_LeavesCommittedPacketVisibleToLaterObserver()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        UnknownPacket packet = new()
        {
            Source = new Callsign("TEST", 0),
            Destination = new Callsign("APRS", 0),
            Raw = "TEST>APRS:?synthetic"
        };
        string? observedRaw = null;
        _service.PacketStored += (_, _) => throw new InvalidOperationException("Observer failed.");
        _service.PacketStored += (_, _) =>
        {
            using AppDbContext reader = _db.Factory.CreateDbContext();
            observedRaw = reader.Packets.Select(record => record.RawInfo).Single();
        };

        await _service.StorePacketAsync(packet, portId: null, cancellationToken: cancellationToken);

        Assert.Equal(packet.Raw, observedRaw);
        await using AppDbContext context = await _db.Factory.CreateDbContextAsync(cancellationToken);
        Assert.Equal(1, await context.Packets.CountAsync(cancellationToken));
    }

    [Fact]
    public async Task StorePacketAsync_OnDatabaseError_ThrowsException()
    {
        // Arrange - use invalid path to force error
        string invalidPath = Path.Combine(Path.GetTempPath(), $"ReadOnlyDir-{Guid.NewGuid():N}", "invalid.db");
        TestDbContextFactory invalidFactory = new(invalidPath);

        await using SqliteRuntimeWriter writer = new(invalidFactory);
        PacketStorageService service = new(writer, _configurationService, _logger);
        bool notified = false;
        service.PacketStored += (_, _) => notified = true;

        PositionPacket packet = new()
        {
            Source = new Callsign("K0OTH", 1),
            Destination = new Callsign("APRS", 0),
            Location = new Coordinate(37.7749, -122.4194),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.HyphenMinus),
            Raw = "K0OTH-1>APRS:=3746.49N/12225.16W-"
        };

        // Act & Assert - directory doesn't exist, can't create database
        await Assert.ThrowsAnyAsync<Exception>(() =>
            service.StorePacketAsync(packet, Guid.NewGuid(), isOutbound: false, TestContext.Current.CancellationToken));
        Assert.False(notified);
    }

    private sealed class TestDbContextFactory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(AppDbContext.CreateOptions(path));

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    [Fact]
    public async Task CleanupOldPacketsAsync_RemovesPacketsOlderThanRetention()
    {
        // Arrange - insert 3 packets: 2 old, 1 recent
        await using (AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            PacketRecord oldPacket1 = new()
            {
                SourceBase = "OLD1",
                SourceSsid = AprsSsid.PrimaryStation,
                DestinationBase = "APRS",
                DestinationSsid = AprsSsid.PrimaryStation,
                PacketType = PacketTypes.Unknown,
                Timestamp = DateTime.UtcNow.AddDays(-35), // Older than 30 days
                RawInfo = "OLD1>APRS:test"
            };

            PacketRecord oldPacket2 = new()
            {
                SourceBase = "OLD2",
                SourceSsid = AprsSsid.PrimaryStation,
                DestinationBase = "APRS",
                DestinationSsid = AprsSsid.PrimaryStation,
                PacketType = PacketTypes.Unknown,
                Timestamp = DateTime.UtcNow.AddDays(-45), // Older than 30 days
                RawInfo = "OLD2>APRS:test"
            };

            PacketRecord recentPacket = new()
            {
                SourceBase = "RECENT",
                SourceSsid = AprsSsid.PrimaryStation,
                DestinationBase = "APRS",
                DestinationSsid = AprsSsid.PrimaryStation,
                PacketType = PacketTypes.Unknown,
                Timestamp = DateTime.UtcNow.AddDays(-10), // Within 30 days
                RawInfo = "RECENT>APRS:test"
            };

            db.Packets.AddRange(oldPacket1, oldPacket2, recentPacket);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        PacketRetentionResult result = await _service.CleanupOldPacketsAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.Succeeded);
        Assert.Equal(2, result.RemovedPackets);
        await using (AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            List<PacketRecord> remaining = await db.Packets.ToListAsync(TestContext.Current.CancellationToken);
            PacketRecord item = Assert.Single(remaining);
            Assert.Equal("RECENT", item.SourceBase);
        }
    }

    [Fact]
    public async Task CleanupOldPacketsAsync_NoOldPackets_DoesNothing()
    {
        // Arrange - insert only recent packets
        await using (AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            PacketRecord recentPacket = new()
            {
                SourceBase = "RECENT",
                SourceSsid = AprsSsid.PrimaryStation,
                DestinationBase = "APRS",
                DestinationSsid = AprsSsid.PrimaryStation,
                PacketType = PacketTypes.Unknown,
                Timestamp = DateTime.UtcNow.AddDays(-5),
                RawInfo = "RECENT>APRS:test"
            };

            db.Packets.Add(recentPacket);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        await _service.CleanupOldPacketsAsync(TestContext.Current.CancellationToken);

        // Assert
        await using (AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            List<PacketRecord> remaining = await db.Packets.ToListAsync(TestContext.Current.CancellationToken);
            Assert.Single(remaining);
        }
    }

    [Fact]
    public async Task CleanupOldPacketsAsync_EnforcesRowBound_AndPreservesPendingMessages()
    {
        _appSettings = _appSettings with
        {
            Aprs = _appSettings.Aprs with { PacketRetentionMaxRows = 2 },
        };
        await using (AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            db.Packets.AddRange(
                CreatePacketRecord("BOUND1", DateTime.UtcNow.AddMinutes(-4)),
                CreatePacketRecord("BOUND2", DateTime.UtcNow.AddMinutes(-3)),
                CreatePacketRecord("BOUND3", DateTime.UtcNow.AddMinutes(-2)),
                new PacketRecord
                {
                    SourceBase = "PENDING",
                    DestinationBase = "APRS",
                    PacketType = PacketTypes.Message,
                    Timestamp = DateTime.UtcNow.AddMinutes(-1),
                    IsOutbound = true,
                    RawInfo = "PENDING>APRS::N0CALL :queued",
                    Message = new MessageDataRecord
                    {
                        AddresseeBase = "N0CALL",
                        Text = "queued",
                        Number = 1,
                        DeliveryStatus = MessageDeliveryStatus.Pending
                    }
                });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await _service.CleanupOldPacketsAsync(TestContext.Current.CancellationToken);

        await using (AppDbContext db = await _db.Factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            List<PacketRecord> remaining = await db.Packets
                .Include(packet => packet.Message)
                .ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(2, remaining.Count);
            PacketRecord pending = Assert.Single(remaining, packet => packet.SourceBase == "PENDING");
            Assert.Equal(MessageDeliveryStatus.Pending, pending.Message!.DeliveryStatus);
        }
    }

    [Fact]
    public async Task CleanupOldPacketsAsync_OnDatabaseError_ReportsTheFailure()
    {
        // Arrange - use invalid path to force error
        string invalidPath = Path.Combine(Path.GetTempPath(), $"ReadOnlyDir-{Guid.NewGuid():N}", "invalid.db");
        TestDbContextFactory invalidFactory = new(invalidPath);

        await using SqliteRuntimeWriter writer = new(invalidFactory);
        PacketStorageService service = new(writer, _configurationService, _logger);

        // Act - the sweep reports the failure instead of throwing or claiming success
        PacketRetentionResult result = await service.CleanupOldPacketsAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
        Assert.Equal(0, result.RemovedPackets);
    }

    private static PacketRecord CreatePacketRecord(string source, DateTime timestamp) =>
        new()
        {
            SourceBase = source,
            SourceSsid = AprsSsid.PrimaryStation,
            DestinationBase = "APRS",
            DestinationSsid = AprsSsid.PrimaryStation,
            PacketType = PacketTypes.Unknown,
            Timestamp = timestamp,
            RawInfo = $"{source}>APRS:test"
        };
}
