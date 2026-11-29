// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Data;
using AetherAprs.Models;
using AetherAprs.Services.Beaconing;
using AetherAprs.Tests.Helpers;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace AetherAprs.Tests.Data;

public sealed class BeaconStateStoreTests
{
    [Fact]
    public async Task LoadAsync_WhenAModeHasNoRow_PersistsTheCompiledPreset()
    {
        using TempAppDatabase database = TempAppDatabase.Create();
        IBeaconStateStore store = StoreFactory.CreateBeaconStateStore(database);

        BeaconStateSnapshot snapshot = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BeaconConfig.CreateWalkPreset(), snapshot.Walk);
        Assert.Equal(BeaconConfig.CreateDrivePreset(), snapshot.Drive);
        Assert.Equal(BeaconConfig.CreateCustomPreset(), snapshot.Custom);

        using AppDbContext context = database.CreateContext();
        List<DynamicBeaconMode> stored = await context.BeaconConfigs.AsNoTracking()
            .Select(record => record.Mode)
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, stored.Count);
        Assert.Contains(DynamicBeaconMode.Walk, stored);
        Assert.Contains(DynamicBeaconMode.Drive, stored);
        Assert.Contains(DynamicBeaconMode.Custom, stored);
    }

    [Fact]
    public async Task LoadAsync_CalledTwice_DoesNotDuplicateTheSeededRows()
    {
        using TempAppDatabase database = TempAppDatabase.Create();
        IBeaconStateStore store = StoreFactory.CreateBeaconStateStore(database);

        await store.LoadAsync(TestContext.Current.CancellationToken);
        await store.LoadAsync(TestContext.Current.CancellationToken);

        using AppDbContext context = database.CreateContext();
        int stored = await context.BeaconConfigs.AsNoTracking()
            .CountAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, stored);
    }

    [Fact]
    public async Task LoadAsync_KeepsTheConfigurationTheOperatorSaved()
    {
        using TempAppDatabase database = TempAppDatabase.Create();
        IBeaconStateStore store = StoreFactory.CreateBeaconStateStore(database);
        BeaconConfig edited = BeaconConfig.CreateWalkPreset() with
        {
            NormalIntervalSeconds = 900,
            BeaconComment = "Edited"
        };
        await store.SaveConfigurationAsync(edited, TestContext.Current.CancellationToken);

        BeaconStateSnapshot snapshot = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(edited, snapshot.Walk);
    }
}
