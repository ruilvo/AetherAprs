// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Data;
using AetherAprs.Data.Entities;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Messaging;
using AetherAprs.Tests.Helpers;

using Xunit;

namespace AetherAprs.Tests.Data;

public sealed class AppDbContextTests
{
    [Fact]
    public void DateTimes_RoundTripAsUtc()
    {
        using TempAppDatabase database = TempAppDatabase.CreateEmpty();
        DateTime timestamp = new(2026, 11, 24, 12, 34, 56, DateTimeKind.Utc);
        DateTime packetTimestamp = timestamp.AddMinutes(-1);
        DateTime nextAttemptAt = timestamp.AddMinutes(1);
        Guid messageId = Guid.NewGuid();

        using (AppDbContext context = database.CreateContext())
        {
            context.Database.EnsureCreated();
            context.Packets.Add(new PacketRecord
            {
                SourceBase = "N0CALL",
                SourceSsid = AprsSsid.PrimaryStation,
                DestinationBase = "APRS",
                DestinationSsid = AprsSsid.PrimaryStation,
                PacketType = "Message",
                Timestamp = timestamp,
                PacketTimestamp = packetTimestamp,
                RawInfo = "raw",
                RawFrameHex = string.Empty,
                RawPath = string.Empty,
                Message = new MessageDataRecord
                {
                    AddresseeBase = "N0CALL",
                    AddresseeSsid = AprsSsid.PrimaryStation,
                    Text = "hello"
                }
            });
            context.OutboxMessages.Add(new OutboxMessageRecord
            {
                Id = messageId,
                AddresseeBase = "N0CALL",
                AddresseeSsid = AprsSsid.PrimaryStation,
                Text = "hello",
                Status = MessageDeliveryStatus.Pending,
                CreatedAt = timestamp,
                ExpiresAt = timestamp.AddHours(1),
                NextAttemptAt = nextAttemptAt,
                UpdatedAt = timestamp
            });
            context.SaveChanges();
        }

        using AppDbContext reloadedContext = database.CreateContext();
        PacketRecord reloaded = Assert.Single(reloadedContext.Packets);

        Assert.Equal(timestamp, reloaded.Timestamp);
        Assert.Equal(DateTimeKind.Utc, reloaded.Timestamp.Kind);
        Assert.Equal(packetTimestamp, reloaded.PacketTimestamp);
        Assert.Equal(DateTimeKind.Utc, reloaded.PacketTimestamp!.Value.Kind);
        OutboxMessageRecord outbox = Assert.Single(reloadedContext.OutboxMessages);
        Assert.Equal(nextAttemptAt, outbox.NextAttemptAt);
        Assert.Equal(DateTimeKind.Utc, outbox.NextAttemptAt!.Value.Kind);
        Assert.Equal(timestamp, outbox.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, outbox.CreatedAt.Kind);
    }
}
