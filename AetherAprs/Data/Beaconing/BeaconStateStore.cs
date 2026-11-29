// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Models;
using AetherAprs.Services.Beaconing;

using Microsoft.EntityFrameworkCore;

namespace AetherAprs.Data.Beaconing;

/// <summary>Durable beacon configuration and mode behind the serialized runtime writer.</summary>
internal sealed class BeaconStateStore(SqliteRuntimeWriter writer, SqliteRuntimeReader reader) : IBeaconStateStore
{
    public async Task<BeaconStateSnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        HashSet<DynamicBeaconMode> present = [];
        BeaconStateSnapshot snapshot = await reader.QueryAsync(async (context, token) =>
        {
            System.Collections.Generic.List<BeaconConfigRecord> records = await context.BeaconConfigs.AsNoTracking().ToListAsync(token).ConfigureAwait(false);
            foreach (BeaconConfigRecord record in records)
            {
                present.Add(record.Mode);
            }

            BeaconingStateRecord? state = await context.BeaconingState.AsNoTracking()
                .FirstOrDefaultAsync(token).ConfigureAwait(false);

            return new BeaconStateSnapshot(
                Find(records, DynamicBeaconMode.Walk),
                Find(records, DynamicBeaconMode.Drive),
                Find(records, DynamicBeaconMode.Custom),
                state?.ActiveMode ?? DynamicBeaconMode.Walk);
        }, cancellationToken).ConfigureAwait(false);

        // A missing row used to be filled from the compiled preset in memory only, so
        // the displayed configuration and the database disagreed until the operator
        // happened to save that mode. Persist the preset now instead.
        if (present.Count < Enum.GetValues<DynamicBeaconMode>().Length)
        {
            await SeedPresetsAsync(cancellationToken).ConfigureAwait(false);
        }

        return snapshot;
    }

    /// <summary>Stores the compiled preset for every mode that has no row yet.</summary>
    private Task SeedPresetsAsync(CancellationToken cancellationToken) =>
        writer.EnqueueAsync("beacon.seed-presets", async (context, token) =>
        {
            System.Collections.Generic.List<BeaconConfigRecord> records = await context.BeaconConfigs
                .AsNoTracking().ToListAsync(token).ConfigureAwait(false);
            HashSet<DynamicBeaconMode> present = [.. records.Select(record => record.Mode)];
            foreach (DynamicBeaconMode mode in Enum.GetValues<DynamicBeaconMode>())
            {
                if (!present.Contains(mode))
                {
                    context.BeaconConfigs.Add(BeaconConfigMapper.ToRecord(CreatePreset(mode)));
                }
            }

            await context.SaveChangesAsync(token).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    public Task<BeaconStateSnapshot> SaveConfigurationAsync(
        BeaconConfig configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Validate before the write is queued so an invalid edit fails at the
        // persistence boundary even when the ViewModel did not catch it.
        configuration.EnsureValid();

        return writer.EnqueueAsync("beacon.save-config", async (context, token) =>
        {
            BeaconConfigRecord? existing = await context.BeaconConfigs
                .FindAsync([configuration.Mode], token).ConfigureAwait(false);
            if (existing is null)
            {
                context.BeaconConfigs.Add(BeaconConfigMapper.ToRecord(configuration));
            }
            else
            {
                BeaconConfigMapper.CopyTo(existing, configuration);
            }

            await context.SaveChangesAsync(token).ConfigureAwait(false);
            return await ReadSnapshotAsync(context, token).ConfigureAwait(false);
        }, cancellationToken);
    }

    public Task<BeaconStateSnapshot> SaveActiveModeAsync(
        DynamicBeaconMode mode, CancellationToken cancellationToken = default) =>
        writer.EnqueueAsync("beacon.save-mode", async (context, token) =>
        {
            BeaconingStateRecord? state = await context.BeaconingState
                .FindAsync([BeaconingStateRecord.SingletonId], token).ConfigureAwait(false);
            if (state is null)
            {
                context.BeaconingState.Add(new BeaconingStateRecord { ActiveMode = mode });
            }
            else
            {
                state.ActiveMode = mode;
            }

            await context.SaveChangesAsync(token).ConfigureAwait(false);
            return await ReadSnapshotAsync(context, token).ConfigureAwait(false);
        }, cancellationToken);

    private static async Task<BeaconStateSnapshot> ReadSnapshotAsync(
        AppDbContext context, CancellationToken cancellationToken)
    {
        System.Collections.Generic.List<BeaconConfigRecord> records = await context.BeaconConfigs.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        BeaconingStateRecord? state = await context.BeaconingState.AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        return new BeaconStateSnapshot(
            Find(records, DynamicBeaconMode.Walk),
            Find(records, DynamicBeaconMode.Drive),
            Find(records, DynamicBeaconMode.Custom),
            state?.ActiveMode ?? DynamicBeaconMode.Walk);
    }

    /// <summary>Falls back to the compiled preset when a mode has never been stored.</summary>
    private static BeaconConfig Find(System.Collections.Generic.List<BeaconConfigRecord> records, DynamicBeaconMode mode)
    {
        BeaconConfigRecord? record = records.FirstOrDefault(candidate => candidate.Mode == mode);
        return record is not null
            ? BeaconConfigMapper.ToConfig(record)
            : CreatePreset(mode);
    }

    private static BeaconConfig CreatePreset(DynamicBeaconMode mode) => mode switch
    {
        DynamicBeaconMode.Walk => BeaconConfig.CreateWalkPreset(),
        DynamicBeaconMode.Drive => BeaconConfig.CreateDrivePreset(),
        _ => BeaconConfig.CreateCustomPreset()
    };
}
