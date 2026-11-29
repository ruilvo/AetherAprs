// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Data;
using AetherAprs.Data.Entities;
using AetherAprs.Services.Ports;
using AetherAprs.Tests.Helpers;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace AetherAprs.Tests.Services.Ports;

public sealed class PortConfigurationServiceTests
{
    [Fact]
    public async Task SetEnabledAsync_WhenPersistFails_KeepsThePublishedValue()
    {
        PortConfig port = new() { Id = Guid.NewGuid(), Name = "RF", IsEnabled = false };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);

        await using (AppDbContext context = db.CreateContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                "DROP TABLE Ports;",
                TestContext.Current.CancellationToken);
        }

        await Assert.ThrowsAnyAsync<Exception>(() =>
            configuration.SetEnabledAsync(port.Id, true, TestContext.Current.CancellationToken));

        PortConfig? stored = configuration.Find(port.Id);
        Assert.NotNull(stored);
        Assert.False(stored!.IsEnabled);
    }

    [Fact]
    public async Task GetPorts_ReturnsIndependentCopies()
    {
        PortConfig port = new() { Id = Guid.NewGuid(), Name = "RF" };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);

        PortConfig published = Assert.Single(configuration.GetPorts());
        published.Name = "mutated";
        published.IsEnabled = true;

        PortConfig? stored = configuration.Find(port.Id);
        Assert.NotNull(stored);
        Assert.Equal("RF", stored!.Name);
        Assert.False(stored.IsEnabled);
    }

    [Fact]
    public async Task Mutations_RaisePortsChangedOnlyWhenTheStateChanged()
    {
        PortConfig port = new() { Id = Guid.NewGuid(), Name = "RF", ShowOnMap = true };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);
        int changes = 0;
        configuration.PortsChanged += (_, _) => changes++;

        await configuration.SetShowOnMapAsync(port.Id, true, TestContext.Current.CancellationToken);
        Assert.Equal(0, changes);

        await configuration.SetShowOnMapAsync(port.Id, false, TestContext.Current.CancellationToken);
        Assert.Equal(1, changes);
        PortConfig? stored = configuration.Find(port.Id);
        Assert.NotNull(stored);
        Assert.False(stored!.ShowOnMap);
    }

    [Fact]
    public async Task UpdateAsync_ForAnUnconfiguredPort_ReportsNoChange()
    {
        using TempAppDatabase db = TempAppDatabase.Create();
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);

        PortConfig? updated = await configuration.UpdateAsync(
            Guid.NewGuid(),
            new PortSettingsEdit { Name = "Missing" },
            TestContext.Current.CancellationToken);

        Assert.Null(updated);
        Assert.Empty(configuration.GetPorts());
    }

    [Fact]
    public async Task UpdateAsync_AppliesThePatchToTheStoredSnapshot_AndKeepsEnablement()
    {
        PortConfig port = new() { Id = Guid.NewGuid(), Name = "RF", IsEnabled = true };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);

        // The editor was seeded with enablement=false and would have written it back
        // under the old replacement contract, silently switching the port off.
        PortConfig? updated = await configuration.UpdateAsync(
            port.Id,
            new PortSettingsEdit { Name = "Renamed" },
            TestContext.Current.CancellationToken);

        Assert.NotNull(updated);
        Assert.Equal("Renamed", updated!.Name);
        Assert.True(updated.IsEnabled);
        Assert.True(Assert.Single(configuration.GetPorts()).IsEnabled);
    }

    [Fact]
    public async Task UpdateAsync_PersistsThePatch_AndPublishesItImmediately()
    {
        PortConfig port = new()
        {
            Id = Guid.NewGuid(),
            Name = "RF",
            TypeSettings = new AprsIsSettings { Server = "old.example" }
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);

        await configuration.UpdateAsync(
            port.Id,
            new PortSettingsEdit
            {
                Name = "New",
                IsRx = false,
                IsTx = true,
                ShowOnMap = false,
                AllowDigipeat = false,
                CredentialsUnavailable = true,
                TypeSettings = new AprsIsSettings { Server = "new.example" }
            },
            TestContext.Current.CancellationToken);

        PortConfig published = Assert.Single(configuration.GetPorts());
        Assert.Equal("New", published.Name);
        Assert.False(published.IsRx);
        Assert.False(published.ShowOnMap);
        Assert.False(published.AllowDigipeat);
        Assert.True(published.CredentialsUnavailable);
        Assert.Equal("new.example", Assert.IsType<AprsIsSettings>(published.TypeSettings).Server);

        // What the operator sees must be what the next launch loads.
        await using (AppDbContext context = db.CreateContext())
        {
            PortRecord stored = Assert.Single(context.Ports.AsNoTracking());
            Assert.Equal("New", stored.Name);
            Assert.False(stored.IsRx);
            Assert.False(stored.ShowOnMap);
            Assert.False(stored.AllowDigipeat);
            Assert.Equal("new.example", stored.AprsIs?.Server);
        }
    }

    [Fact]
    public async Task UpdateAsync_WhenAnEnablementToggleLandedFirst_KeepsTheToggle()
    {
        PortConfig port = new() { Id = Guid.NewGuid(), Name = "RF", IsEnabled = false };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);

        await configuration.SetEnabledAsync(port.Id, true, TestContext.Current.CancellationToken);

        await configuration.UpdateAsync(
            port.Id,
            new PortSettingsEdit { Name = "Renamed" },
            TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(configuration.GetPorts()).IsEnabled);
    }

    [Fact]
    public async Task SetShowOnMapAsync_DoesNotRevertSettingsWrittenByAnEdit()
    {
        PortConfig port = new() { Id = Guid.NewGuid(), Name = "RF", ShowOnMap = true };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);

        await configuration.UpdateAsync(
            port.Id,
            new PortSettingsEdit { Name = "Renamed", IsRx = false },
            TestContext.Current.CancellationToken);

        await configuration.SetShowOnMapAsync(port.Id, false, TestContext.Current.CancellationToken);

        PortConfig stored = Assert.Single(configuration.GetPorts());
        Assert.False(stored.ShowOnMap);
        Assert.Equal("Renamed", stored.Name);
        Assert.False(stored.IsRx);
    }
}
