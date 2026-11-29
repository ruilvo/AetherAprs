// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Data;
using AetherAprs.Extensions;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Tests.Helpers;
using AetherAprs.Transports.Kiss;

using Geo;

using Microsoft.EntityFrameworkCore;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Services.Ports;

public sealed class PortServiceTests
{
    [Fact]
    public async Task UpdatePortAsyncPersistsAprsIsSettings()
    {
        PortConfig existingPort = new()
        {
            Id = Guid.NewGuid(),
            Name = "Old name",
            TypeSettings = new AprsIsSettings
            {
                Server = "old.example",
                ServerPort = 14580,
                Passcode = "old-passcode",
                Filter = "m/10"
            },
            IsRx = true,
            IsTx = false
        };
        using TempAppDatabase db = TempAppDatabase.Create(existingPort);
        PortService service = await CreateAndInitializeServiceAsync(db);
        PortConfig updatedPort = new()
        {
            Id = existingPort.Id,
            Name = "Updated name",
            TypeSettings = new AprsIsSettings
            {
                Server = "new.example",
                ServerPort = 14501,
                Passcode = "new-passcode",
                Filter = "m/50"
            },
            IsRx = false,
            IsTx = true,
            ShowOnMap = false
        };

        await service.UpdatePortAsync(existingPort.Id, PortSettingsEdit.From(updatedPort));

        PortConfig persisted = Assert.Single(service.Ports);
        AprsIsSettings? aprsIsSettings = persisted.GetAprsIsSettings();
        Assert.Equal("Updated name", persisted.Name);
        Assert.NotNull(aprsIsSettings);
        Assert.Equal("new.example", aprsIsSettings.Server);
        Assert.Equal(14501, aprsIsSettings.ServerPort);
        Assert.Equal("new-passcode", aprsIsSettings.Passcode);
        Assert.Equal("m/50", aprsIsSettings.Filter);
        Assert.False(persisted.IsRx);
        Assert.True(persisted.IsTx);
        Assert.False(persisted.ShowOnMap);

        PortService reloaded = await CreateAndInitializeServiceAsync(db);
        PortConfig fromDb = Assert.Single(reloaded.Ports);
        Assert.Equal("Updated name", fromDb.Name);
        Assert.Equal("new.example", fromDb.GetAprsIsSettings()?.Server);
    }

    [Fact]
    public async Task UpdatePortAsync_DoesNotRevertTheEnablementTheOperatorChose()
    {
        // The editor was opened while the port was disabled. A save from that stale
        // form must not switch a port the operator enabled in the meantime back off.
        PortConfig existingPort = new() { Id = Guid.NewGuid(), Name = "Port", IsEnabled = false };
        using TempAppDatabase db = TempAppDatabase.Create(existingPort);
        PortService service = await CreateAndInitializeServiceAsync(db);

        await service.UpdatePortAsync(
            existingPort.Id,
            new PortSettingsEdit { Name = "Renamed" });

        PortConfig persisted = Assert.Single(service.Ports);
        Assert.Equal("Renamed", persisted.Name);
        Assert.False(persisted.IsEnabled);
    }

    [Fact]
    public async Task UpdatePortAsyncRaisesPortsChangedAfterSaving()
    {
        PortConfig existingPort = new() { Id = Guid.NewGuid(), Name = "Port" };
        using TempAppDatabase db = TempAppDatabase.Create(existingPort);
        PortService service = await CreateAndInitializeServiceAsync(db);
        int changeCount = 0;
        service.PortsChanged += (_, _) => changeCount++;

        await service.UpdatePortAsync(existingPort.Id, new PortSettingsEdit { Name = "Updated" });

        Assert.Equal(1, changeCount);
    }

    [Fact]
    public async Task UpdatePortAsyncWithUnknownIdDoesNotSaveOrRaiseEvent()
    {
        using TempAppDatabase db = TempAppDatabase.Create();
        PortService service = CreateService(db);
        int changeCount = 0;
        service.PortsChanged += (_, _) => changeCount++;

        await service.UpdatePortAsync(Guid.NewGuid(), new PortSettingsEdit { Name = "Missing" });

        Assert.Empty(service.Ports);
        Assert.Equal(0, changeCount);
        using AppDbContext context = db.CreateContext();
        Assert.Empty(context.Ports.AsNoTracking());
    }

    [Fact]
    public async Task AddPortAsyncPersistsPortAndRaisesPortsChanged()
    {
        using TempAppDatabase db = TempAppDatabase.Create();
        PortService service = await CreateAndInitializeServiceAsync(db);
        int changeCount = 0;
        service.PortsChanged += (_, _) => changeCount++;
        PortConfig port = new() { Id = Guid.NewGuid(), Name = "New port" };

        await service.AddPortAsync(port);

        // The service publishes a snapshot copy, so compare identity by value.
        PortConfig published = Assert.Single(service.Ports);
        Assert.Equal(port.Id, published.Id);
        Assert.Equal(port.Name, published.Name);
        Assert.Equal(1, changeCount);
        PortService reloaded = await CreateAndInitializeServiceAsync(db);
        Assert.Equal("New port", Assert.Single(reloaded.Ports).Name);
    }

    [Fact]
    public async Task RemovePortAsyncRemovesPortAndRaisesPortsChanged()
    {
        PortConfig existingPort = new() { Id = Guid.NewGuid(), Name = "Port" };
        using TempAppDatabase db = TempAppDatabase.Create(existingPort);
        PortService service = await CreateAndInitializeServiceAsync(db);
        int changeCount = 0;
        service.PortsChanged += (_, _) => changeCount++;

        await service.RemovePortAsync(existingPort.Id);

        Assert.Empty(service.Ports);
        Assert.Equal(1, changeCount);
        PortService reloaded = await CreateAndInitializeServiceAsync(db);
        Assert.Empty(reloaded.Ports);
    }

    [Fact]
    public async Task SendPacketAsyncOnEnabledPortWithNullTypeSettingsThrowsNotRunning()
    {
        PortConfig port = new()
        {
            Id = Guid.NewGuid(),
            Name = "Broken port",
            IsEnabled = true,
            TypeSettings = null
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        PortService service = CreateService(db);
        PositionPacket packet = new()
        {
            Source = new Callsign("N0CALL", 1),
            Destination = new Callsign("APRS"),
            Location = new Coordinate(0, 0)
        };

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SendPacketAsync(port.Id, packet));

        Assert.Contains("is not running", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetPortEnabledAsyncWithNullTypeSettingsKeepsTheSavedIntentEnabled()
    {
        PortConfig port = new()
        {
            Id = Guid.NewGuid(),
            Name = "Broken port",
            IsEnabled = false,
            TypeSettings = null
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        PortService service = await CreateAndInitializeServiceAsync(db);

        // A connect the transport rejects must not rewrite the operator's choice:
        // the intent stays enabled, the failure is visible, and supervision retries.
        await service.SetPortEnabledAsync(port.Id, true);

        Assert.True(Assert.Single(service.Ports).IsEnabled);
        using AppDbContext context = db.CreateContext();
        Assert.True(Assert.Single(context.Ports.AsNoTracking()).IsEnabled);

        await service.SetPortEnabledAsync(port.Id, false);
    }

    [Fact]
    public async Task UpdatePortAsync_WhenSessionActive_RestartsModemWithNewSettings()
    {
        Guid portId = Guid.NewGuid();
        PortConfig port = new()
        {
            Id = portId,
            Name = "KISS",
            IsEnabled = false,
            IsTx = true,
            TypeSettings = new KissSettings
            {
                Transport = new TcpKissTransportSettings { Host = "127.0.0.1", Port = 8001 }
            }
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        CountingKissStreamFactory factory = new();
        PortService service = await CreateAndInitializeServiceAsync(db, factory);

        await service.SetPortEnabledAsync(portId, true);
        Assert.Equal(1, factory.OpenCount);

        await service.UpdatePortAsync(
            portId,
            new PortSettingsEdit
            {
                Name = "KISS-updated",
                IsRx = true,
                IsTx = true,
                TypeSettings = new KissSettings
                {
                    Transport = new TcpKissTransportSettings { Host = "127.0.0.1", Port = 8002 }
                }
            });

        Assert.Equal(2, factory.OpenCount);
        PortConfig persisted = Assert.Single(service.Ports);
        Assert.Equal("KISS-updated", persisted.Name);
        KissSettings kiss = Assert.IsType<KissSettings>(persisted.TypeSettings);
        TcpKissTransportSettings tcp = Assert.IsType<TcpKissTransportSettings>(kiss.Transport);
        Assert.Equal(8002, tcp.Port);

        await service.SetPortEnabledAsync(portId, false);
    }

    [Fact]
    public async Task SetPortEnabledAsync_WhenPersistFails_LeavesMemoryUnchanged()
    {
        Guid portId = Guid.NewGuid();
        PortConfig port = new()
        {
            Id = portId,
            Name = "KISS",
            IsEnabled = false,
            TypeSettings = new KissSettings
            {
                Transport = new TcpKissTransportSettings { Host = "127.0.0.1", Port = 8001 }
            }
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        PortService service = await CreateAndInitializeServiceAsync(db);

        // Remove the table so the durable write fails after the read succeeded.
        using (AppDbContext context = db.CreateContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                "DROP TABLE Ports;",
                TestContext.Current.CancellationToken);
        }

        await Assert.ThrowsAnyAsync<Exception>(
            () => service.SetPortEnabledAsync(portId, true));

        Assert.False(Assert.Single(service.Ports).IsEnabled);
    }

    [Fact]
    public async Task AddPortAsync_WhenPersistFails_DoesNotPublishToMemory()
    {
        using TempAppDatabase db = TempAppDatabase.Create();
        PortService service = await CreateAndInitializeServiceAsync(db);

        using (AppDbContext context = db.CreateContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                "DROP TABLE Ports;",
                TestContext.Current.CancellationToken);
        }

        PortConfig port = new() { Id = Guid.NewGuid(), Name = "New port" };

        await Assert.ThrowsAnyAsync<Exception>(() => service.AddPortAsync(port));

        Assert.Empty(service.Ports);
    }

    [Fact]
    public async Task UpdatePortAsync_WhenPersistFails_KeepsPreviousSettings()
    {
        Guid portId = Guid.NewGuid();
        PortConfig port = new()
        {
            Id = portId,
            Name = "Original",
            IsEnabled = false,
            TypeSettings = new KissSettings
            {
                Transport = new TcpKissTransportSettings { Host = "127.0.0.1", Port = 8001 }
            }
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        PortService service = await CreateAndInitializeServiceAsync(db);

        using (AppDbContext context = db.CreateContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                "DROP TABLE Ports;",
                TestContext.Current.CancellationToken);
        }

        PortSettingsEdit updated = new()
        {
            Name = "Renamed",
            TypeSettings = new KissSettings
            {
                Transport = new TcpKissTransportSettings { Host = "127.0.0.1", Port = 8002 }
            }
        };

        await Assert.ThrowsAnyAsync<Exception>(() => service.UpdatePortAsync(portId, updated));

        Assert.Equal("Original", Assert.Single(service.Ports).Name);
    }

    [Fact]
    public async Task SetPortEnabledAsync_WhenAlreadyEnabled_StillEnsuresSessionRuns()
    {
        Guid portId = Guid.NewGuid();
        PortConfig port = new()
        {
            Id = portId,
            Name = "KISS",
            IsEnabled = true,
            TypeSettings = new KissSettings
            {
                Transport = new TcpKissTransportSettings { Host = "127.0.0.1", Port = 8001 }
            }
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        CountingKissStreamFactory factory = new();
        PortService service = await CreateAndInitializeServiceAsync(db, factory);

        // The persisted intent says enabled but no session was ever started;
        // enabling again must converge the runtime instead of short-circuiting.
        await service.SetPortEnabledAsync(portId, true);

        Assert.Equal(1, factory.OpenCount);
        Assert.True(Assert.Single(service.Ports).IsEnabled);

        await service.SetPortEnabledAsync(portId, false);
    }

    private static PortService CreateService(
        TempAppDatabase db,
        IKissStreamFactory? kissStreamFactory = null)
    {
        kissStreamFactory ??= new KissStreamFactory([new TcpKissStreamConnector()]);
        MockPacketStorageService mockPacketStorage = new();
        IKeepAliveService mockKeepAliveService = Substitute.For<IKeepAliveService>();
        MockDigipeaterService mockDigipeaterService = new();
        return TestPortService.Create(
            db,
            TestSessionManager.Create(TestModemFactory.Create(kissStreamFactory: kissStreamFactory)),
            new TestPortService.PortServiceCollaborators
            {
                PacketStorageService = mockPacketStorage,
                DigipeaterService = mockDigipeaterService,
                KeepAliveService = mockKeepAliveService
            });
    }

    private static async Task<PortService> CreateAndInitializeServiceAsync(
        TempAppDatabase db,
        IKissStreamFactory? kissStreamFactory = null)
    {
        PortService service = CreateService(db, kissStreamFactory);
        await service.InitializeAsync(TestContext.Current.CancellationToken);
        return service;
    }

    private sealed class MockPacketStorageService : IPacketStorageService
    {
#pragma warning disable CS0067 // Event is never used - required by interface
        public event EventHandler? PacketStored;
        public event EventHandler<StoragePressureEventArgs>? StoragePressureDetected;
#pragma warning restore CS0067

        public Task StorePacketAsync(AprsPacket packet, Guid? portId, bool isOutbound = false, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<PacketRetentionResult> CleanupOldPacketsAsync(CancellationToken cancellationToken = default) => Task.FromResult(PacketRetentionResult.NothingRemoved);

        public Task EnsureOutboundMessageAsync(MessagePacket packet, Guid? portId, int retryCount,
            DateTimeOffset? nextRetryTime, Guid? logicalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UpdateOutboundMessageStatusAsync(AprsAddress addressee, int messageNumber,
            AetherAprs.Models.Messaging.MessageDeliveryStatus deliveryStatus, int retryCount,
            DateTimeOffset? nextRetryTime, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class MockDigipeaterService : IDigipeaterService
    {
        public IReadOnlyList<DigipeatTarget> GetDigipeatTargets(
            AprsPacket packet,
            Guid sourcePortId,
            bool sourcePortIsAprsIs,
            IReadOnlyList<PortInfo> availablePorts) => [];

        public IReadOnlyList<DigipeatDecision> Evaluate(
            AprsPacket packet,
            Guid sourcePortId,
            bool sourcePortIsAprsIs,
            IReadOnlyList<PortInfo> availablePorts) => [];

        public IReadOnlyList<DigipeatDecisionRecord> GetRecentDecisions(int maximum = DigipeatDecisionLog.DefaultCapacity) => [];

        public long GetDecisionCount(DigipeatReason reason) => 0;
    }

    private sealed class CountingKissStreamFactory : IKissStreamFactory
    {
        public int OpenCount { get; private set; }

        public IReadOnlyCollection<Type> SupportedTransports { get; } =
            [typeof(TcpKissTransportSettings)];

        public Task<Stream> OpenAsync(KissSettings settings, CancellationToken cancellationToken = default)
        {
            OpenCount++;
            // Never-EOF duplex stub so KissModem.Start does not exit immediately.
            return Task.FromResult<Stream>(new NeverEofMemoryStream());
        }
    }

    private sealed class NeverEofMemoryStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return 0;
            }

            return 0;
        }
    }

}
