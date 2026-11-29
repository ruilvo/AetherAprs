// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Data;
using AetherAprs.Data.Entities;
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

    [Fact]
    public async Task SaveConfigurationAsync_RejectsAnInvertedSpeedBand()
    {
        using TempAppDatabase database = TempAppDatabase.Create();
        IBeaconStateStore store = StoreFactory.CreateBeaconStateStore(database);

        // The record setters accept each value on its own; only the persisted
        // combination is nonsensical, so the store must refuse it.
        BeaconConfig inverted = BeaconConfig.CreateDrivePreset() with
        {
            SlowSpeedThresholdKmh = 80,
            FastSpeedThresholdKmh = 60,
        };

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.SaveConfigurationAsync(inverted, TestContext.Current.CancellationToken));

        using AppDbContext context = database.CreateContext();
        Assert.Empty(await context.BeaconConfigs.AsNoTracking()
            .ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LoadAsync_ClampsARowStoredOutsideTheAcceptedRange()
    {
        using TempAppDatabase database = TempAppDatabase.Create();
        using (AppDbContext context = database.CreateContext())
        {
            context.BeaconConfigs.Add(new BeaconConfigRecord
            {
                Mode = DynamicBeaconMode.Walk,
                DisplayName = "Walk",
                SlowIntervalSeconds = -30,
                NormalIntervalSeconds = 0,
                FastIntervalSeconds = -5,
                SlowSpeedThresholdKmh = 120,
                FastSpeedThresholdKmh = 5,
                CourseChangeThresholdDegrees = 999,
                MinimumDistanceMeters = -10,
                BeaconComment = new string('x', 80),
            });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        IBeaconStateStore store = StoreFactory.CreateBeaconStateStore(database);
        BeaconStateSnapshot snapshot = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.True(BeaconConfigValidation.IsValidInterval(snapshot.Walk.SlowIntervalSeconds));
        Assert.True(BeaconConfigValidation.IsValidInterval(snapshot.Walk.NormalIntervalSeconds));
        Assert.True(BeaconConfigValidation.IsValidInterval(snapshot.Walk.FastIntervalSeconds));
        Assert.True(BeaconConfigValidation.HasOrderedIntervals(
            snapshot.Walk.SlowIntervalSeconds,
            snapshot.Walk.NormalIntervalSeconds,
            snapshot.Walk.FastIntervalSeconds));
        Assert.True(BeaconConfigValidation.HasOrderedSpeedThresholds(
            snapshot.Walk.SlowSpeedThresholdKmh,
            snapshot.Walk.FastSpeedThresholdKmh));
        Assert.True(BeaconConfigValidation.IsValidCourseChangeThreshold(
            snapshot.Walk.CourseChangeThresholdDegrees));
        Assert.True(BeaconConfigValidation.IsValidMinimumDistance(
            snapshot.Walk.MinimumDistanceMeters));
        Assert.True(BeaconConfigValidation.IsValidComment(snapshot.Walk.BeaconComment));
    }
}
