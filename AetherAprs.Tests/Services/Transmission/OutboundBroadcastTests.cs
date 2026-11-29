// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Ports;
using AetherAprs.Services.Transmission;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Services.Transmission;

public sealed class OutboundBroadcastTests
{
    [Fact]
    public void EnabledTransmitPorts_ReturnsOnlyEnabledTransmittingPorts()
    {
        PortConfig enabledTx = CreatePort("TX");
        PortConfig disabled = CreatePort("DISABLED", isEnabled: false);
        PortConfig receiveOnly = CreatePort("RX", isTx: false);
        IPortService portService = Substitute.For<IPortService>();
        portService.Ports.Returns([enabledTx, disabled, receiveOnly]);
        OutboundBroadcast broadcast = CreateBroadcast(portService, out _);

        IReadOnlyList<PortConfig> ports = broadcast.EnabledTransmitPorts();

        Assert.Equal([enabledTx], ports);
    }

    [Fact]
    public async Task SendAsync_RecordsOneHistoryRowPerPortThatAcceptedThePacket()
    {
        PortConfig first = CreatePort("FIRST");
        PortConfig second = CreatePort("SECOND");
        IPortService portService = Substitute.For<IPortService>();
        OutboundBroadcast broadcast = CreateBroadcast(portService, out IPacketStorageService storage);
        PositionPacket packet = CreatePacket();

        OutboundBroadcastResult result = await broadcast.SendAsync(
            packet, [first, second], TestContext.Current.CancellationToken);

        Assert.Equal(["FIRST", "SECOND"], result.SentPortNames);
        Assert.Empty(result.Failures);
        Assert.True(result.AnySent);
        await storage.Received(1).StorePacketAsync(packet, first.Id, isOutbound: true, Arg.Any<CancellationToken>());
        await storage.Received(1).StorePacketAsync(packet, second.Id, isOutbound: true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_WhenOneRouteFails_StillTransmitsOnTheRest()
    {
        PortConfig refused = CreatePort("REFUSED");
        PortConfig accepted = CreatePort("ACCEPTED");
        IPortService portService = Substitute.For<IPortService>();
        portService.SendPacketAsync(refused.Id, Arg.Any<AprsPacket>())
            .Returns(Task.FromException(new InvalidOperationException("port is faulted")));
        OutboundBroadcast broadcast = CreateBroadcast(portService, out IPacketStorageService storage);
        PositionPacket packet = CreatePacket();

        OutboundBroadcastResult result = await broadcast.SendAsync(
            packet, [refused, accepted], TestContext.Current.CancellationToken);

        Assert.Equal(["ACCEPTED"], result.SentPortNames);
        OutboundPortFailure failure = Assert.Single(result.Failures);
        Assert.Equal(refused.Id, failure.Port.Id);
        Assert.IsType<InvalidOperationException>(failure.Error);
        await storage.DidNotReceive().StorePacketAsync(
            Arg.Any<AprsPacket>(), refused.Id, Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await storage.Received(1).StorePacketAsync(
            packet, accepted.Id, isOutbound: true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_WhenNoRouteAcceptsThePacket_ReportsNoSend()
    {
        PortConfig refused = CreatePort("REFUSED");
        IPortService portService = Substitute.For<IPortService>();
        portService.SendPacketAsync(refused.Id, Arg.Any<AprsPacket>())
            .Returns(Task.FromException(new InvalidOperationException("port is faulted")));
        OutboundBroadcast broadcast = CreateBroadcast(portService, out _);

        OutboundBroadcastResult result = await broadcast.SendAsync(
            CreatePacket(), [refused], TestContext.Current.CancellationToken);

        Assert.False(result.AnySent);
        Assert.Single(result.Failures);
    }

    [Fact]
    public async Task SendAsync_WhenTheHistoryWriteFails_StillReportsThePacketAsSent()
    {
        PortConfig port = CreatePort("TX");
        IPortService portService = Substitute.For<IPortService>();
        OutboundBroadcast broadcast = CreateBroadcast(portService, out IPacketStorageService storage);
        storage.StorePacketAsync(
                Arg.Any<AprsPacket>(), port.Id, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("history is unavailable")));

        OutboundBroadcastResult result = await broadcast.SendAsync(
            CreatePacket(), [port], TestContext.Current.CancellationToken);

        Assert.Equal(["TX"], result.SentPortNames);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task SendMessageAsync_RecordsTheSingleHistoryRowBeforeTheFirstAttempt()
    {
        PortConfig first = CreatePort("FIRST");
        PortConfig second = CreatePort("SECOND");
        IPortService portService = Substitute.For<IPortService>();
        OutboundBroadcast broadcast = CreateBroadcast(portService, out IPacketStorageService storage);
        MessagePacket packet = CreateMessagePacket();
        Guid logicalId = Guid.NewGuid();
        bool recordedBeforeSend = false;
        portService.SendPacketAsync(Arg.Any<Guid>(), Arg.Any<AprsPacket>()).Returns(_ =>
        {
            recordedBeforeSend = storage.ReceivedCalls().Any();
            return Task.CompletedTask;
        });

        OutboundBroadcastResult result = await broadcast.SendMessageAsync(
            packet, logicalId, [first, second], TestContext.Current.CancellationToken);

        Assert.Equal(["FIRST", "SECOND"], result.SentPortNames);
        Assert.True(recordedBeforeSend);
        await storage.Received(1).RecordOutboundMessageAsync(
            packet, first.Id, logicalId, Arg.Any<CancellationToken>());
        await storage.DidNotReceive().RecordOutboundMessageAsync(
            packet, second.Id, logicalId, Arg.Any<CancellationToken>());
        await storage.DidNotReceive().StorePacketAsync(
            Arg.Any<AprsPacket>(), Arg.Any<Guid?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendMessageAsync_WhenTheFirstRouteFails_RecordsTheRowOnTheNextAttempt()
    {
        PortConfig refused = CreatePort("REFUSED");
        PortConfig accepted = CreatePort("ACCEPTED");
        IPortService portService = Substitute.For<IPortService>();
        portService.SendPacketAsync(refused.Id, Arg.Any<AprsPacket>())
            .Returns(Task.FromException(new InvalidOperationException("port is faulted")));
        OutboundBroadcast broadcast = CreateBroadcast(portService, out IPacketStorageService storage);
        MessagePacket packet = CreateMessagePacket();
        Guid logicalId = Guid.NewGuid();

        OutboundBroadcastResult result = await broadcast.SendMessageAsync(
            packet, logicalId, [refused, accepted], TestContext.Current.CancellationToken);

        Assert.Equal(["ACCEPTED"], result.SentPortNames);
        await storage.Received(1).RecordOutboundMessageAsync(
            packet, refused.Id, logicalId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_WhenCancelled_StopsTheRemainingRoutes()
    {
        PortConfig port = CreatePort("TX");
        IPortService portService = Substitute.For<IPortService>();
        OutboundBroadcast broadcast = CreateBroadcast(portService, out _);
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            broadcast.SendAsync(CreatePacket(), [port], cancellation.Token));

        await portService.DidNotReceive().SendPacketAsync(Arg.Any<Guid>(), Arg.Any<AprsPacket>());
    }

    private static OutboundBroadcast CreateBroadcast(
        IPortService portService,
        out IPacketStorageService storage)
    {
        storage = Substitute.For<IPacketStorageService>();
        return new OutboundBroadcast(portService, storage, NullLogger<OutboundBroadcast>.Instance);
    }

    private static PortConfig CreatePort(string name, bool isEnabled = true, bool isTx = true) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        IsEnabled = isEnabled,
        IsRx = true,
        IsTx = isTx,
        TypeSettings = new AprsIsSettings()
    };

    private static PositionPacket CreatePacket() => new()
    {
        Source = new Callsign("N0CALL"),
        Destination = new Callsign("APRS")
    };

    private static MessagePacket CreateMessagePacket() => new()
    {
        Source = new Callsign("N0CALL"),
        Destination = new Callsign("APRS"),
        Addressee = AprsAddress.FromCallsign(new Callsign("K0OTH")),
        Text = "Hello",
        MessageNumber = 1
    };
}
