// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Linq;

using AetherAprs.Configuration;
using AetherAprs.Data;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Models;
using AetherAprs.Modems;
using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;
using AetherAprs.Tests.Helpers;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AetherAprs.Tests.Data;

/// <summary>
/// Covers the on-disk lifecycle of the application database: a fresh file is
/// migrated and seeded, the migrated file reopens with its data, and a failed
/// upgrade preserves what was there instead of leaving a half-applied schema.
/// </summary>
public sealed class DatabaseLifecycleTests
{
    [Fact]
    public void MigratedDatabaseReopensWithItsSyntheticData()
    {
        using TempAppDatabase db = TempAppDatabase.CreateEmpty();

        CreateInitializer(db).Initialize();

        using (AppDbContext writer = db.CreateContext())
        {
            // Two packets with distinct receipt times stand in for a real history.
            writer.Packets.Add(CreatePacket("CT7ALW", new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc)));
            writer.Packets.Add(CreatePacket("N1ABC", new DateTime(2026, 11, 21, 9, 30, 0, DateTimeKind.Utc)));
            writer.SaveChanges();
        }

        // Release every pooled handle so the reopen exercises the file, not a cache.
        SqliteConnection.ClearAllPools();

        using AppDbContext reopened = db.CreateContext();
        Assert.Equal(2, reopened.Packets.Count());
        Assert.Equal(
            ["CT7ALW", "N1ABC"],
            reopened.Packets.OrderBy(packet => packet.Timestamp).Select(packet => packet.SourceBase));

        // The seeded defaults survive the same reopen.
        Assert.Equal(3, reopened.BeaconConfigs.Count());
        Assert.Equal(DynamicBeaconMode.Walk, Assert.Single(reopened.BeaconingState).ActiveMode);
    }

    [Fact]
    public void ReopenAfterMigrationIsIdempotent()
    {
        using TempAppDatabase db = TempAppDatabase.CreateEmpty();

        CreateInitializer(db).Initialize();

        // A second initializer over the migrated file must not re-run migrations
        // or re-seed, which is what an app restart does.
        CreateInitializer(db).Initialize();

        using AppDbContext context = db.CreateContext();
        Assert.Equal(3, context.BeaconConfigs.Count());
        Assert.Single(context.BeaconingState);
    }

    [Fact]
    public void FailedUpgradePreservesTheDatabaseAndReportsTheCopy()
    {
        // EnsureCreated produces a populated schema with no migration history, so
        // the next migration attempt collides with the existing tables. That is
        // exactly the shape of a broken upgrade.
        using TempAppDatabase db = TempAppDatabase.Create();

        using (AppDbContext seed = db.CreateContext())
        {
            seed.Packets.Add(CreatePacket("CT7ALW", new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc)));
            seed.SaveChanges();
        }

        DatabaseUpgradeException exception = Assert.Throws<DatabaseUpgradeException>(
            () => CreateInitializer(db).Initialize());

        Assert.NotNull(exception.BackupPath);
        Assert.True(File.Exists(exception.BackupPath));

        // The preserved copy still holds the row, which is the whole point: the
        // operator can recover the data that existed before the failed upgrade.
        string preservedPath = exception.BackupPath!;
        Assert.Equal(1, CountPacketsInFile(preservedPath));
    }

    [Fact]
    public void FailedUpgradeDoesNotLatchSoTheNextAttemptRetries()
    {
        using TempAppDatabase db = TempAppDatabase.Create();
        AppSavedDataInitializer initializer = CreateInitializer(db);

        Assert.Throws<DatabaseUpgradeException>(() => initializer.Initialize());

        // A failed upgrade must stay retryable: a later launch that succeeds (for
        // example after the operator restores the backup) has to be able to try.
        Assert.Throws<DatabaseUpgradeException>(() => initializer.Initialize());
    }

    [Fact]
    public void PreservedCopyIsReusedInsteadOfOverwrittenOnEachRetry()
    {
        using TempAppDatabase db = TempAppDatabase.Create();
        AppSavedDataInitializer initializer = CreateInitializer(db);

        Assert.Throws<DatabaseUpgradeException>(() => initializer.Initialize());
        DatabaseUpgradeException second = Assert.Throws<DatabaseUpgradeException>(
            () => initializer.Initialize());

        // At most one pre-upgrade copy is kept, so repeated failed starts cannot
        // fill the volume with backups.
        Assert.NotNull(second.BackupPath);
        string[] backups = Directory.GetFiles(db.Directory, "*.pre-migration.bak");
        Assert.Single(backups);
    }

    [Fact]
    public void UpgradingFromThePreviousMigration_KeepsSoundcardPortsAndAppliesTheModeDefaults()
    {
        // An existing soundcard row predates Mode/TuneOffsetHz/DeviceId. The upgrade
        // adds three nullable columns, so the row must survive and every new value must
        // fall back to the domain defaults rather than to a zeroed slot (T-035).
        const string previousMigration = "20261130152707_AddOutboxRoutePortIds";

        using TempAppDatabase db = TempAppDatabase.CreateEmpty();

        Guid portId = Guid.NewGuid();
        PortConfig original = new()
        {
            Id = portId,
            Name = "Legacy Radio",
            IsRx = true,
            IsTx = true,
            TypeSettings = new SoundcardSettings
            {
                PttMode = PttMode.SpeakerMic,
                TxDelayMs = 250,
                TxTailMs = 40,
                SlotTimeMs = 120,
                Persist = 200
            }
        };

        using (AppDbContext context = db.CreateContext())
        {
            // Move the file back to the schema that shipped before this migration, then
            // write the row through raw SQL: the current model already knows the new
            // columns, so only the old schema can prove the upgrade path.
            context.GetService<IMigrator>().Migrate(previousMigration);

            context.Database.ExecuteSql($"""
                INSERT INTO "Ports"
                    ("Id", "Name", "IsEnabled", "IsRx", "IsTx", "ShowOnMap", "AllowDigipeat", "Type",
                     "Afsk_PttMode", "Afsk_TxDelayMs", "Afsk_TxTailMs", "Afsk_SlotTimeMs", "Afsk_Persist")
                VALUES
                    ({portId}, {"Legacy Radio"}, {false}, {true}, {true}, {true}, {true}, {"afsk"},
                     {(int)PttMode.SpeakerMic}, {250}, {40}, {120}, {200});
                """);
        }

        // Release every pooled handle so the upgrade runs against the file, not a cache.
        SqliteConnection.ClearAllPools();

        using (AppDbContext upgrade = db.CreateContext())
        {
            upgrade.Database.Migrate();
        }

        SqliteConnection.ClearAllPools();

        using AppDbContext reopened = db.CreateContext();
        PortRecord stored = Assert.Single(reopened.Ports.AsNoTracking());

        // The row kept its identity and timings, and the three new columns are null:
        // the migration added no non-nullable column with a fabricated value.
        Assert.Equal(original.Id, stored.Id);
        Assert.Equal(original.Name, stored.Name);
        Assert.NotNull(stored.Afsk);
        Assert.Equal((int)PttMode.SpeakerMic, stored.Afsk!.PttMode);
        Assert.Equal(250, stored.Afsk.TxDelayMs);
        Assert.Equal(40, stored.Afsk.TxTailMs);
        Assert.Equal(120, stored.Afsk.SlotTimeMs);
        Assert.Equal(200, stored.Afsk.Persist);
        Assert.Null(stored.Afsk.Mode);
        Assert.Null(stored.Afsk.TuneOffsetHz);
        Assert.Null(stored.Afsk.DeviceId);
        Assert.Null(stored.Afsk.Fx25TxEnabled);

        // The mapper supplies the defaults the operator sees: Bell 202 1200 baud, no
        // tuning offset, the platform's default device, and FX.25 transmit off.
        PortConfig loaded = PortRecordMapper.ToConfig(stored);
        SoundcardSettings afsk = Assert.IsType<SoundcardSettings>(loaded.TypeSettings);
        Assert.Equal(ModemMode.Bell202_1200, afsk.Mode);
        Assert.Equal(SoundcardSettings.DefaultMode, afsk.Mode);
        Assert.Equal(Hertz.Zero, afsk.TuneOffset);
        Assert.Equal(SoundcardSettings.DefaultTuneOffset, afsk.TuneOffset);
        Assert.Equal(AudioDeviceId.PlatformDefault, afsk.DeviceId);
        Assert.Equal(PttMode.SpeakerMic, afsk.PttMode);
        Assert.Equal(250, afsk.TxDelayMs);

        // The column added for FX.25 transmit stayed null, and a null loads as off: a row
        // written by a build that predates the setting keeps sending plain frames
        // (ADR-0014 rule 2).
        Assert.NotNull(afsk.Fx25);
        Assert.False(afsk.Fx25.TransmitEnabled);
    }

    private static AppSavedDataInitializer CreateInitializer(TempAppDatabase db) =>
        new(db.Factory, NullLogger<AppSavedDataInitializer>.Instance);

    private static PacketRecord CreatePacket(string source, DateTime timestampUtc) => new()
    {
        SourceBase = source,
        SourceSsid = 0,
        DestinationBase = "APRS",
        DestinationSsid = 0,
        PacketType = "Position",
        RawInfo = "!4903.50N/07201.75W-Test",
        RawFrameHex = "00",
        RawPath = "WIDE1-1",
        IsOutbound = false,
        Timestamp = timestampUtc,
        PacketTimestamp = timestampUtc,
    };

    private static int CountPacketsInFile(string path)
    {
        using AppDbContext context = new(AppDbContext.CreateOptions(path, pooling: false));
        return context.Packets.Count();
    }
}
