// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration.Settings;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Models.Messaging;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Packets;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AetherAprs.Data.Packets;

internal sealed class PacketStorageService(
    SqliteRuntimeWriter writer,
    IConfigurationService configurationService,
    ILogger<PacketStorageService> logger) : IPacketStorageService
{
    private const int CleanupBatchSize = 250;

    public event EventHandler? PacketStored;

    public event EventHandler<StoragePressureEventArgs>? StoragePressureDetected;

    public async Task StorePacketAsync(AprsPacket packet, Guid? portId, bool isOutbound = false, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogDebug("Storing {Direction} packet of type {Type}",
                isOutbound ? "outbound" : "inbound", packet.GetType().Name);

            PacketRecord record = PacketRecordMapper.ToRecord(packet, portId, DateTimeOffset.UtcNow, isOutbound);
            await writer.EnqueueAsync("packet.insert", async (context, token) =>
            {
                context.Packets.Add(record);
                return await context.SaveChangesAsync(token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);

            logger.LogDebug("Stored {Direction} {PacketType} packet",
                isOutbound ? "outbound" : "inbound", record.PacketType);
        }
        catch (Exception ex)
        {
            if (ex is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 13 or 14 })
            {
                NotifyStoragePressure(ex);
                PacketRetentionResult cleanup = await CleanupOldPacketsAsync(cancellationToken).ConfigureAwait(false);
                if (!cleanup.Succeeded)
                {
                    logger.LogWarning(
                        cleanup.Error,
                        "Retention sweep after storage pressure failed; the database is still over its limits.");
                }
            }

            logger.LogError(ex, "Failed to store {PacketType} packet", packet.GetType().Name);
            throw; // Re-throw to make errors more visible
        }

        NotifyPacketStored();
    }

    public async Task RecordOutboundMessageAsync(
        MessagePacket packet,
        Guid? portId,
        Guid logicalId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);

        PacketRecord newRecord = PacketRecordMapper.ToRecord(
            packet, portId, DateTimeOffset.UtcNow, isOutbound: true, logicalId: logicalId);
        bool inserted = await writer.EnqueueAsync("packet.record-outbound-message", async (context, token) =>
        {
            bool exists = await FindOutboundMessageByLogicalId(context, logicalId)
                .AnyAsync(token)
                .ConfigureAwait(false);
            if (exists)
            {
                return false;
            }

            context.Packets.Add(newRecord);
            await context.SaveChangesAsync(token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

        if (inserted)
        {
            NotifyPacketStored();
        }
    }

    private void NotifyPacketStored()
    {
        if (PacketStored is not { } handlers)
        {
            return;
        }

        foreach (EventHandler handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "PacketStored subscriber failed after commit.");
            }
        }
    }

    private void NotifyStoragePressure(Exception exception)
    {
        if (StoragePressureDetected is not { } handlers)
        {
            return;
        }

        foreach (EventHandler<StoragePressureEventArgs> handler in handlers.GetInvocationList().Cast<EventHandler<StoragePressureEventArgs>>())
        {
            try
            {
                handler(this, new StoragePressureEventArgs("store", exception));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Storage pressure subscriber failed.");
            }
        }
    }

    public async Task<PacketRetentionResult> CleanupOldPacketsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return PacketRetentionResult.Removed(await SweepAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The caller owns reporting: the maintenance worker and the storage-pressure
            // path both know the context the sweep failed in.
            return PacketRetentionResult.Failed(ex);
        }
    }

    private async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        // One snapshot for the whole sweep: re-reading Current between the age and
        // row-bound passes could apply a newly saved window to rows selected by the
        // previous one.
        AprsSettings aprs = configurationService.Current.Aprs;
        int retentionDays = aprs.PacketRetentionDays;
        DateTime cutoffDate = DateTime.UtcNow.AddDays(-retentionDays);
        int maximumRows = Math.Max(1, aprs.PacketRetentionMaxRows);

        int removedByAge = 0;
        while (true)
        {
            int removed = await writer.EnqueueAsync("packet.cleanup-age", (context, token) =>
                DeleteOldestEligibleBatchAsync(context, context.Packets.Where(packet => packet.Timestamp < cutoffDate),
                    CleanupBatchSize, token), cancellationToken).ConfigureAwait(false);
            removedByAge += removed;
            if (removed < CleanupBatchSize)
            {
                break;
            }
        }

        int removedByBound = 0;
        while (true)
        {
            (int excess, int removed) = await writer.EnqueueAsync("packet.cleanup-bound", async (context, token) =>
            {
                int excess = await context.Packets.CountAsync(token).ConfigureAwait(false) - maximumRows;
                int deleted = excess <= 0 ? 0 : await DeleteOldestEligibleBatchAsync(context, context.Packets,
                    Math.Min(CleanupBatchSize, excess), token).ConfigureAwait(false);
                return (excess, deleted);
            }, cancellationToken).ConfigureAwait(false);
            if (excess <= 0)
            {
                break;
            }

            if (removed == 0)
            {
                logger.LogWarning(
                    "Packet storage remains above {MaximumRows} rows because pending outbound messages are protected.",
                    maximumRows);
                break;
            }

            removedByBound += removed;
            if (removed == excess)
            {
                break;
            }
        }

        int total = removedByAge + removedByBound;
        if (total > 0)
        {
            logger.LogInformation(
                "Cleaned up {Count} packet records ({AgeCount} expired, {BoundCount} over storage bound).",
                total,
                removedByAge,
                removedByBound);
        }

        return total;
    }

    /// <summary>
    /// Deletes one batch of eligible rows, oldest first.
    /// </summary>
    /// <remarks>
    /// The batch is ordered by the primary key rather than by <c>Timestamp</c>: row
    /// ids are assigned in insertion order, the primary key already covers that
    /// order, and a timestamp ordering made SQLite sort the whole candidate set on
    /// every batch inside the single serialized writer.
    /// </remarks>
    private static async Task<int> DeleteOldestEligibleBatchAsync(
        AppDbContext context,
        IQueryable<PacketRecord> candidates,
        int batchSize,
        CancellationToken cancellationToken)
    {
        // The outbox owns open outbound work, so its open rows are what protects a
        // history row from being pruned.
        List<Guid> openMessageIds = await context.OutboxMessages
            .Where(message => message.Status == MessageDeliveryStatus.Pending
                || message.Status == MessageDeliveryStatus.Queued)
            .Select(message => message.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        List<long> ids = await candidates
            .Where(packet => !packet.IsOutbound
                || packet.Message == null
                || packet.Message.LogicalId == null
                || !openMessageIds.Contains(packet.Message.LogicalId.Value))
            .OrderBy(packet => packet.Id)
            .Select(packet => packet.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return ids.Count == 0
            ? 0
            : await context.Packets
                .Where(packet => ids.Contains(packet.Id))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IQueryable<PacketRecord> FindOutboundMessageByLogicalId(
        AppDbContext context, Guid logicalId)
        => context.Packets.Where(packet =>
            packet.IsOutbound && packet.PacketType == PacketTypes.Message &&
            packet.Message != null && packet.Message.LogicalId == logicalId);
}
