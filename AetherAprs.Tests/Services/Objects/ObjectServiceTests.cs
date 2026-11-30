// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Configuration.Settings;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Factories.Packets;
using AetherAprs.Models;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Models.Objects;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Contracts;
using AetherAprs.Services.Objects;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Ports;
using AetherAprs.Services.Transmission;

using Geo;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Services.Objects;

public sealed class ObjectServiceTests
{
    [Fact]
    public async Task CreateOrUpdateAsync_TransmitsLiveObjectOnTxPorts_AndStores()
    {
        PortConfig port = CreateTxPort();
        FakePortService portService = new(port);
        IPacketStorageService storage = Substitute.For<IPacketStorageService>();
        ObjectService service = CreateObjectService(portService, storage);

        await service.CreateOrUpdateAsync(
            "OBJ1",
            new Coordinate(38.5, -9.0),
            SymbolTable.Primary,
            SymbolCode.HyphenMinus,
            comment: "Test object",
            cancellationToken: TestContext.Current.CancellationToken);

        AprsPacket sent = Assert.Single(portService.SentPackets);
        ObjectPacket packet = Assert.IsType<ObjectPacket>(sent);
        Assert.Equal("OBJ1", packet.Name);
        Assert.True(packet.IsLive);
        Assert.Equal(38.5, packet.Location.Latitude);
        Assert.Equal(-9.0, packet.Location.Longitude);
        Assert.Equal(new Symbol(SymbolTable.Primary, SymbolCode.HyphenMinus), packet.Symbol);
        Assert.Equal("Test object", packet.Comment);

        await storage.Received(1).StorePacketAsync(
            sent,
            port.Id,
            isOutbound: true,
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CreateOrUpdateAsync_NoTxPorts_Throws()
    {
        PortConfig port = new()
        {
            Id = Guid.NewGuid(),
            Name = "RX-only",
            IsEnabled = true,
            IsTx = false,
            IsRx = true,
            TypeSettings = new AprsIsSettings()
        };
        ObjectService service = CreateObjectService(new FakePortService(port), Substitute.For<IPacketStorageService>());

        // The caller needs the reason as a domain state, not as a message it has to
        // parse, so the failure carries the operator-visible category.
        BroadcastFailedException failure = await Assert.ThrowsAsync<BroadcastFailedException>(
            () => service.CreateOrUpdateAsync(
                "OBJ1",
                new Coordinate(38.5, -9.0),
                SymbolTable.Primary,
                SymbolCode.HyphenMinus,
                cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(BroadcastFailure.NoTransmitRoute, failure.Failure);
    }

    [Fact]
    public async Task KillAsync_TransmitsKilledObject_WithLastKnownPosition()
    {
        PortConfig port = CreateTxPort();
        FakePortService portService = new(port);
        IPacketStorageService storage = Substitute.For<IPacketStorageService>();

        // Pre-populate the query service with a live object record.
        PacketRecord record = PacketRecordMapper.ToRecord(
            new ObjectPacket
            {
                Source = new Callsign("N0CALL", 1),
                Destination = new Callsign("APRS"),
                Name = "OBJ1",
                IsLive = true,
                Location = new Coordinate(38.5, -9.0),
                Symbol = new Symbol(SymbolTable.Alternate, SymbolCode.HyphenMinus),
                Comment = "Original"
            },
            port.Id,
            DateTimeOffset.UtcNow,
            isOutbound: true);

        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetMostRecentObjectsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), TestContext.Current.CancellationToken)
            .Returns([record]);

        ObjectService service = CreateObjectService(portService, storage, query);

        await service.KillAsync("OBJ1", TestContext.Current.CancellationToken);

        AprsPacket sent = Assert.Single(portService.SentPackets);
        ObjectPacket packet = Assert.IsType<ObjectPacket>(sent);
        Assert.Equal("OBJ1", packet.Name);
        Assert.False(packet.IsLive);
        Assert.Equal(38.5, packet.Location.Latitude);
        Assert.Equal(-9.0, packet.Location.Longitude);
        Assert.Equal(new Symbol(SymbolTable.Alternate, SymbolCode.HyphenMinus), packet.Symbol);
        Assert.Equal("Original", packet.Comment);

        await storage.Received(1).StorePacketAsync(
            sent,
            port.Id,
            isOutbound: true,
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task KillAsync_UnknownName_Throws()
    {
        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetMostRecentObjectsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), TestContext.Current.CancellationToken)
            .Returns([]);

        ObjectService service = CreateObjectService(
            new FakePortService(CreateTxPort()),
            Substitute.For<IPacketStorageService>(),
            query);

        BroadcastFailedException failure = await Assert.ThrowsAsync<BroadcastFailedException>(
            () => service.KillAsync("UNKNOWN", TestContext.Current.CancellationToken));
        Assert.Equal(BroadcastFailure.UnknownObject, failure.Failure);
    }

    [Fact]
    public async Task GetObjectsAsync_ReturnsMappedPackets()
    {
        PacketRecord record = PacketRecordMapper.ToRecord(
            new ObjectPacket
            {
                Source = new Callsign("N0CALL", 1),
                Destination = new Callsign("APRS"),
                Name = "OBJ1",
                IsLive = false,
                Location = new Coordinate(38.5, -9.0),
                Symbol = new Symbol(SymbolTable.Primary, SymbolCode.HyphenMinus)
            },
            null,
            DateTimeOffset.UtcNow,
            isOutbound: false);

        IPacketQueryService query = Substitute.For<IPacketQueryService>();
        query.GetMostRecentObjectsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<string?>(), TestContext.Current.CancellationToken)
            .Returns([record]);

        ObjectService service = CreateObjectService(
            new FakePortService(CreateTxPort()),
            Substitute.For<IPacketStorageService>(),
            query);

        IReadOnlyList<ObjectPacket> objects = await service.GetObjectsAsync(TestContext.Current.CancellationToken);

        ObjectPacket packet = Assert.Single(objects);
        Assert.Equal("OBJ1", packet.Name);
        Assert.False(packet.IsLive);
    }

    private static PortConfig CreateTxPort() => new()
    {
        Id = Guid.NewGuid(),
        Name = "TX",
        IsEnabled = true,
        IsTx = true,
        IsRx = true,
        TypeSettings = new AprsIsSettings()
    };

    private static ObjectService CreateObjectService(
        IPortService portService,
        IPacketStorageService storage,
        IPacketQueryService? query = null)
    {
        IConfigurationService configuration = Substitute.For<IConfigurationService>();
        configuration.Current.Returns(new AppSettings
        {
            Aprs = new AprsSettings
            {
                Callsign = "N0CALL",
                Ssid = (AprsSsid)1
            }
        });

        IAprsPortSettingsResolver resolver = Substitute.For<IAprsPortSettingsResolver>();
        resolver.GetCallsign("N0CALL").Returns("N0CALL-1");

        return new ObjectService(
            new OutboundBroadcast(portService, storage, NullLogger<OutboundBroadcast>.Instance),
            query ?? Substitute.For<IPacketQueryService>(),
            configuration,
            resolver,
            new TestPacketFactory(),
            NullLogger<ObjectService>.Instance);
    }

    private sealed class FakePortService(params PortConfig[] ports) : IPortService
    {
        private readonly List<PortConfig> _ports = [.. ports];

        public IReadOnlyList<PortConfig> Ports => _ports;
        public event EventHandler? PortsChanged
        {
            add { }
            remove { }
        }
        public event EventHandler<PortPacketReceivedEventArgs>? PacketReceived;
        public List<AprsPacket> SentPackets { get; } = [];

        public void RaisePacketReceived(PortPacketReceivedEventArgs args) =>
            PacketReceived?.Invoke(this, args);

        public Task SendPacketAsync(Guid id, AprsPacket packet)
        {
            SentPackets.Add(packet);
            return Task.CompletedTask;
        }

        public Task AddPortAsync(PortConfig port) => Task.CompletedTask;
        public Task UpdatePortAsync(Guid id, PortSettingsEdit settings) => Task.CompletedTask;
        public Task RemovePortAsync(Guid id) => Task.CompletedTask;
        public Task SetPortEnabledAsync(Guid id, bool enabled) => Task.CompletedTask;
        public Task SetPortShowOnMapAsync(Guid id, bool showOnMap) => Task.CompletedTask;
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TestPacketFactory : IPacketFactory
    {
        public PositionPacket CreatePositionPacket(
            LocationData location,
            string callsign,
            SymbolTable symbolTable,
            SymbolCode symbolCode,
            double? course = null,
            string? comment = null,
            char? symbolOverlay = null) => new()
            {
                Source = Parse(callsign),
                Destination = new Callsign("APRS"),
                Location = location.Location,
                Symbol = new Symbol(symbolTable, symbolCode, symbolOverlay)
            };

        public MessagePacket CreateMessagePacket(
            string sourceCallsign,
            AprsAddress addressee,
            string messageText,
            int? messageNumber = null) => new()
            {
                Source = Parse(sourceCallsign),
                Destination = new Callsign("APRS"),
                Addressee = addressee,
                Text = messageText,
                MessageNumber = messageNumber
            };

        public MessageAckPacket CreateAckPacket(
            string sourceCallsign,
            AprsAddress addressee,
            int messageNumber) => new()
            {
                Source = Parse(sourceCallsign),
                Destination = new Callsign("APRS"),
                Addressee = addressee,
                MessageNumber = messageNumber
            };

        public MessageRejPacket CreateRejPacket(
            string sourceCallsign,
            AprsAddress addressee,
            int messageNumber) => new()
            {
                Source = Parse(sourceCallsign),
                Destination = new Callsign("APRS"),
                Addressee = addressee,
                MessageNumber = messageNumber
            };

        public ObjectPacket CreateObjectPacket(
            string sourceCallsign,
            string name,
            Coordinate location,
            SymbolTable symbolTable,
            SymbolCode symbolCode,
            bool isLive = true,
            string? comment = null) => new()
            {
                Source = Parse(sourceCallsign),
                Destination = new Callsign("APRS"),
                Name = name,
                IsLive = isLive,
                Location = location,
                Symbol = new Symbol(symbolTable, symbolCode),
                Comment = comment
            };

        public ItemPacket CreateItemPacket(
            string sourceCallsign,
            string name,
            Coordinate location,
            SymbolTable symbolTable,
            SymbolCode symbolCode,
            bool isLive = true,
            string? comment = null) => new()
            {
                Source = Parse(sourceCallsign),
                Destination = new Callsign("APRS"),
                Name = name,
                IsLive = isLive,
                Location = location,
                Symbol = new Symbol(symbolTable, symbolCode),
                Comment = comment
            };

        public BulletinPacket CreateBulletinPacket(
            string sourceCallsign,
            string name,
            string text,
            int? messageNumber = null) => new()
            {
                Source = Parse(sourceCallsign),
                Destination = new Callsign("APRS"),
                Name = name,
                Text = text,
                MessageNumber = messageNumber
            };

        private static Callsign Parse(string callsign)
        {
            string[] parts = callsign.Split('-');
            return parts.Length > 1
                ? new Callsign(parts[0], int.Parse(parts[1]))
                : new Callsign(parts[0]);
        }
    }
}
