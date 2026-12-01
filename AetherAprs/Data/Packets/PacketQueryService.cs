// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Models.Aprs;
using AetherAprs.Services.Packets;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AetherAprs.Data.Packets;

/// <summary>Materializes packet history through the runtime reader for feature consumers.</summary>
internal sealed class PacketQueryService(
    SqliteRuntimeReader reader,
    ILogger<PacketQueryService> logger) : IPacketQueryService, IDisposable
{
    private const int MinSsid = 0;
    private const int MaxSsid = 15;

    /// <summary>
    /// The character that makes the next character in a <c>LIKE</c> pattern literal.
    /// </summary>
    private const string LikeEscapeCharacter = "\\";

    private volatile bool _disposed;

    public Task<IReadOnlyDictionary<string, PacketRecord>> GetMostRecentPacketsAsync(
        int limit = 1000,
        DateTimeOffset? cutoffTime = null,
        string? filterText = null,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyDictionary<string, PacketRecord>>(nameof(GetMostRecentPacketsAsync), async (context, ct) =>
        {
            // A correlated subquery selects the newest row per station without grouping by
            // a projected key: an anonymous-type GroupBy selector compiles to
            // Expression.New, which the trimmer cannot verify so it reports IL2026.
            //
            // Each inner MAX(Id) is answered by the (SourceBase, SourceSsid, Id) index,
            // so the outer scan costs one index seek per row instead of a table scan.
            IQueryable<PacketRecord> packets = FilterBySourceText(ApplyCutoff(context.Packets, cutoffTime), filterText);
            List<PacketRecord> latest = await GetLatestAsync(NewestPerStation(packets), limit, ct)
                .ConfigureAwait(false);
            return ByCallsign(latest);
        }, cancellationToken);

    public Task<IReadOnlyDictionary<string, PacketRecord>> GetMostRecentPositionPacketsAsync(
        int limit = 1000,
        DateTimeOffset? cutoffTime = null,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyDictionary<string, PacketRecord>>(nameof(GetMostRecentPositionPacketsAsync), async (context, ct) =>
        {
            IQueryable<PacketRecord> packets = ApplyCutoff(
                context.Packets.Where(packet => packet.Position != null),
                cutoffTime);
            List<PacketRecord> latest = await GetLatestAsync(NewestPerStation(packets), limit, ct)
                .ConfigureAwait(false);
            return ByCallsign(latest);
        }, cancellationToken);

    public Task<IReadOnlyList<PacketRecord>> GetPacketsByPortAsync(
        Guid portId,
        int limit = 500,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<PacketRecord>>(nameof(GetPacketsByPortAsync), async (context, ct) =>
            await GetLatestAsync(context.Packets.Where(packet => packet.PortId == portId), limit, ct)
                .ConfigureAwait(false), cancellationToken);

    public Task<IReadOnlyList<PacketRecord>> GetPacketsByCallsignAsync(
        string callsign,
        int limit = 500,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<PacketRecord>>(nameof(GetPacketsByCallsignAsync), async (context, ct) =>
        {
            IQueryable<PacketRecord> query = FilterByCallsign(context.Packets, callsign);
            return await GetLatestAsync(query, limit, ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task<IReadOnlyList<PacketRecord>> GetPacketsByCallsignPageAsync(
        string callsign,
        PacketPageCursor? cursor = null,
        int pageSize = 50,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<PacketRecord>>(nameof(GetPacketsByCallsignPageAsync), async (context, ct) =>
        {
            IQueryable<PacketRecord> query = FilterByCallsign(context.Packets, callsign);
            return await GetLatestPageAsync(ApplyCursor(query, cursor), pageSize, ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task<IReadOnlyList<PositionTrailPoint>> GetPositionTrailPointsAsync(
        DateTimeOffset? cutoffTime = null,
        int limit = 5000,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<PositionTrailPoint>>(nameof(GetPositionTrailPointsAsync), async (context, ct) =>
        {
            IQueryable<PacketRecord> query = ApplyCutoff(
                context.Packets.Where(packet => packet.Position != null),
                cutoffTime);

            // Trail rendering reads the coordinate and nothing else, so the query
            // projects five columns instead of materializing every owned report type
            // and the raw frames for up to five thousand rows.
            List<PositionTrailRow> rows = await query
                .OrderByDescending(packet => packet.Id)
                .Take(limit)
                .Select(packet => new PositionTrailRow
                {
                    Id = packet.Id,
                    RawSource = packet.RawSource,
                    SourceBase = packet.SourceBase,
                    SourceSsid = packet.SourceSsid,
                    Timestamp = packet.Timestamp,
                    Location = packet.Position!.Location
                })
                .ToListAsync(ct).ConfigureAwait(false);

            List<PositionTrailPoint> points = [with(rows.Count)];
            foreach (PositionTrailRow row in rows)
            {
                points.Add(new PositionTrailPoint(
                    row.Id,
                    AprsAddress.Parse(row.RawSource.Length > 0
                        ? row.RawSource
                        : AprsSsidExtensions.FormatCallsign(row.SourceBase, row.SourceSsid)),
                    ToUtcInstant(row.Timestamp),
                    row.Location));
            }

            return points;
        }, cancellationToken);

    public Task<IReadOnlyList<PacketRecord>> GetMostRecentObjectsAsync(
        int limit = 1000,
        DateTimeOffset? cutoffTime = null,
        string? filterText = null,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<PacketRecord>>(nameof(GetMostRecentObjectsAsync), async (context, ct) =>
            await GetLatestPerOwnedNameAsync(
                context,
                FilterByObjectText(
                    ApplyCutoff(context.Packets.Where(packet => packet.Object != null), cutoffTime),
                    filterText),
                packet => packet.Object!.Name,
                limit,
                ct).ConfigureAwait(false), cancellationToken);

    public Task<IReadOnlyList<PacketRecord>> GetMostRecentItemsAsync(
        int limit = 1000,
        DateTimeOffset? cutoffTime = null,
        string? filterText = null,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<PacketRecord>>(nameof(GetMostRecentItemsAsync), async (context, ct) =>
            await GetLatestPerOwnedNameAsync(
                context,
                FilterByItemText(
                    ApplyCutoff(context.Packets.Where(packet => packet.Item != null), cutoffTime),
                    filterText),
                packet => packet.Item!.Name,
                limit,
                ct).ConfigureAwait(false), cancellationToken);

    public async Task<IReadOnlyList<PacketRecord>> GetPacketsByObjectNameAsync(
        string name,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string? trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return [];
        }

        return await ReadAsync<IReadOnlyList<PacketRecord>>(nameof(GetPacketsByObjectNameAsync), async (context, ct) =>
            await GetLatestAsync(FilterByObjectName(context.Packets, trimmed), limit, ct).ConfigureAwait(false), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PacketRecord>> GetPacketsByObjectNamePageAsync(
        string name,
        PacketPageCursor? cursor = null,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string? trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return [];
        }

        return await ReadAsync<IReadOnlyList<PacketRecord>>(nameof(GetPacketsByObjectNamePageAsync), async (context, ct) =>
        {
            IQueryable<PacketRecord> query = FilterByObjectName(context.Packets, trimmed);
            return await GetLatestPageAsync(ApplyCursor(query, cursor), pageSize, ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<PacketRecord>> GetBulletinsAsync(
        int limit = 500,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<PacketRecord>>(nameof(GetBulletinsAsync), async (context, ct) =>
            await GetLatestAsync(context.Packets.Where(packet => packet.Bulletin != null), limit, ct)
                .ConfigureAwait(false), cancellationToken);

    public Task<IReadOnlyList<PacketRecord>> GetMessagePacketsAsync(
        int limit = 500,
        CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<PacketRecord>>(nameof(GetMessagePacketsAsync), async (context, ct) =>
        {
            // The window is the newest messages, not "newest plus still pending":
            // delivery state is not part of this row, so open work is restored from
            // the outbox by identity and never needs to be fished out of history.
            List<long> recentIds = await context.Packets
                .Where(packet => packet.PacketType == PacketTypes.Message && packet.Message != null)
                .OrderByDescending(packet => packet.Id)
                .Take(limit)
                .Select(packet => packet.Id)
                .ToListAsync(ct).ConfigureAwait(false);

            return await GetLatestByIdsAsync(context, recentIds, limit, ct).ConfigureAwait(false);
        }, cancellationToken);

    public void Dispose() => _disposed = true;

    private async Task<T> ReadAsync<T>(
        string operation,
        Func<AppDbContext, CancellationToken, Task<T>> query,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            return await reader.QueryAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Packet query {Operation} failed", operation);
            throw;
        }
    }

    /// <summary>
    /// Restricts a query to packets received at or after the cutoff, so the
    /// timestamp index does the filtering instead of a bounded in-memory pass.
    /// </summary>
    private static IQueryable<PacketRecord> ApplyCutoff(
        IQueryable<PacketRecord> packets, DateTimeOffset? cutoffTime)
    {
        if (cutoffTime is not { } cutoff)
        {
            return packets;
        }

        DateTime cutoffUtc = cutoff.UtcDateTime;
        return packets.Where(packet => packet.Timestamp >= cutoffUtc);
    }

    private static IQueryable<PacketRecord> NewestPerStation(IQueryable<PacketRecord> packets) =>
        packets.Where(packet => packet.Id == packets
            .Where(inner => inner.SourceBase == packet.SourceBase
                && inner.SourceSsid == packet.SourceSsid
                && inner.RawSource == packet.RawSource)
            .Max(inner => inner.Id));

    private static IQueryable<PacketRecord> FilterByCallsign(IQueryable<PacketRecord> packets, string callsign)
    {
        string baseCallsign = callsign;
        AprsSsid? ssid = null;
        int dashIndex = callsign.IndexOf('-');
        if (dashIndex > 0 && dashIndex < callsign.Length - 1)
        {
            baseCallsign = callsign[..dashIndex];
            if (int.TryParse(callsign.AsSpan(dashIndex + 1), out int parsedSsid) && parsedSsid is >= MinSsid and <= MaxSsid)
            {
                ssid = (AprsSsid)parsedSsid;
            }
            // Invalid SSIDs still fall back to matching the base callsign.
        }

        // A station APRS-IS named with an address AX.25 cannot carry is stored whole
        // in RawSource, so the identifier is matched exactly first and the base/SSID
        // split only narrows an ordinary callsign.
        IQueryable<PacketRecord> query = packets.Where(packet =>
            packet.RawSource == callsign || packet.SourceBase == baseCallsign);
        if (ssid is { } sourceSsid)
        {
            query = query.Where(packet => packet.SourceSsid == sourceSsid);
        }

        return query;
    }

    private static IQueryable<PacketRecord> FilterByObjectName(IQueryable<PacketRecord> packets, string name) =>
        packets.Where(packet =>
            (packet.Object != null && packet.Object.Name == name) ||
            (packet.Item != null && packet.Item.Name == name));

    /// <summary>
    /// Keeps only the stations whose address contains the operator's filter text.
    /// </summary>
    /// <remarks>
    /// The match is a case-insensitive substring done in SQL, so the display window
    /// never decides what a search can find. <c>LIKE</c> uses an explicit escape
    /// character because the text is data: a typed <c>%</c> must match a percent
    /// sign, not stand for everything.
    /// </remarks>
    private static IQueryable<PacketRecord> FilterBySourceText(IQueryable<PacketRecord> packets, string? filterText)
    {
        if (string.IsNullOrWhiteSpace(filterText))
        {
            return packets;
        }

        string pattern = LikePattern(filterText);
        return packets.Where(packet =>
            EF.Functions.Like(packet.SourceBase, pattern, LikeEscapeCharacter) ||
            EF.Functions.Like(packet.RawSource, pattern, LikeEscapeCharacter));
    }

    private static IQueryable<PacketRecord> FilterByObjectText(IQueryable<PacketRecord> packets, string? filterText)
    {
        if (string.IsNullOrWhiteSpace(filterText))
        {
            return packets;
        }

        string pattern = LikePattern(filterText);
        return packets.Where(packet => EF.Functions.Like(packet.Object!.Name, pattern, LikeEscapeCharacter));
    }

    private static IQueryable<PacketRecord> FilterByItemText(IQueryable<PacketRecord> packets, string? filterText)
    {
        if (string.IsNullOrWhiteSpace(filterText))
        {
            return packets;
        }

        string pattern = LikePattern(filterText);
        return packets.Where(packet => EF.Functions.Like(packet.Item!.Name, pattern, LikeEscapeCharacter));
    }

    /// <summary>
    /// Wraps a search text in wildcards, escaping the characters <c>LIKE</c> reads as
    /// syntax so the text always means itself.
    /// </summary>
    private static string LikePattern(string filterText)
    {
        string trimmed = filterText.Trim();
        StringBuilder builder = new(trimmed.Length + 4);
        builder.Append('%');
        foreach (char character in trimmed)
        {
            if (character is '%' or '_' || character == LikeEscapeCharacter[0])
            {
                builder.Append(LikeEscapeCharacter[0]);
            }

            builder.Append(character);
        }

        builder.Append('%');
        return builder.ToString();
    }

    private static Task<List<PacketRecord>> GetLatestByIdsAsync(
        AppDbContext context, List<long> ids, int limit, CancellationToken cancellationToken) =>
        GetLatestAsync(context.Packets.Where(packet => ids.Contains(packet.Id)), limit, cancellationToken);

    /// <summary>
    /// Reads whole rows on purpose: the packet type is only known after the row is
    /// materialized, so the caller needs whichever owned payload that type carries.
    /// The row count is bounded by <paramref name="limit"/> and every caller is a
    /// latest-per-station or single-port read, not a history scan.
    /// </summary>
    private static Task<List<PacketRecord>> GetLatestAsync(
        IQueryable<PacketRecord> query, int limit, CancellationToken cancellationToken) =>
        query.OrderByDescending(packet => packet.Id).Take(limit).ToListAsync(cancellationToken);

    /// <summary>
    /// The newest report per object or item name. Both owned tables carry a name, so
    /// the two callers differ only in which table they read.
    /// </summary>
    private static async Task<IReadOnlyList<PacketRecord>> GetLatestPerOwnedNameAsync(
        AppDbContext context,
        IQueryable<PacketRecord> applicable,
        Expression<Func<PacketRecord, string>> nameOf,
        int limit,
        CancellationToken cancellationToken)
    {
        List<long> maxIds = await applicable
            .GroupBy(nameOf)
            .Select(group => group.Max(packet => packet.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return await GetLatestByIdsAsync(context, maxIds, limit, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies a stable <c>(timestamp, id)</c> cursor: rows older than the cursor
    /// timestamp, or rows that share it with a smaller id, belong to later pages.
    /// </summary>
    private static IQueryable<PacketRecord> ApplyCursor(IQueryable<PacketRecord> query, PacketPageCursor? cursor)
    {
        if (cursor is not { } pageCursor)
        {
            return query;
        }

        DateTime timestamp = pageCursor.Timestamp.UtcDateTime;
        long id = pageCursor.Id;
        return query.Where(packet =>
            packet.Timestamp < timestamp ||
            (packet.Timestamp == timestamp && packet.Id < id));
    }

    /// <summary>
    /// Reads one page ordered by receipt time and then row id. Both keys descend so
    /// the newest row is first and ties on a shared timestamp keep a total order.
    /// </summary>
    private static Task<List<PacketRecord>> GetLatestPageAsync(
        IQueryable<PacketRecord> query, int limit, CancellationToken cancellationToken) =>
        query
            .OrderByDescending(packet => packet.Timestamp)
            .ThenByDescending(packet => packet.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    private static Dictionary<string, PacketRecord> ByCallsign(IEnumerable<PacketRecord> packets) =>
        packets.ToDictionary(packet => packet.Source.Text);

    private static DateTimeOffset ToUtcInstant(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    /// <summary>Projection carrier for one trail row; never an entity.</summary>
    private sealed class PositionTrailRow
    {
        public long Id { get; set; }

        public string RawSource { get; set; } = string.Empty;

        public string SourceBase { get; set; } = string.Empty;

        public AprsSsid SourceSsid { get; set; }

        public DateTime Timestamp { get; set; }

        public Geo.Coordinate Location { get; set; } = new();
    }
}
