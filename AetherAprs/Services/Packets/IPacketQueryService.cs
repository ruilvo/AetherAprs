// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Data.Entities;

namespace AetherAprs.Services.Packets;

/// <summary>
/// Service for querying packet data from the database.
/// This is the primary read interface for all packet queries.
/// </summary>
/// <remarks>
/// The time cutoff is part of the query, not a filter the caller applies afterwards.
/// Filtering a bounded "newest per station" set in memory silently drops every older
/// report the operator asked for, so a display range is always pushed into SQL where
/// the timestamp index can use it.
/// </remarks>
public interface IPacketQueryService
{
    /// <summary>
    /// Gets the most recent packet per source callsign.
    /// </summary>
    /// <param name="limit">Maximum number of distinct sources to return.</param>
    /// <param name="cutoffTime">
    /// Optional lower bound on receipt time; packets older than it are not considered
    /// when picking the newest per station.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Dictionary of source callsign to most recent packet record.</returns>
    Task<IReadOnlyDictionary<string, PacketRecord>> GetMostRecentPacketsAsync(int limit = 1000, DateTimeOffset? cutoffTime = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the most recent position packet per source callsign.
    /// </summary>
    /// <param name="limit">Maximum number of distinct sources to return.</param>
    /// <param name="cutoffTime">Optional lower bound on receipt time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Dictionary of source callsign to most recent position packet record.</returns>
    Task<IReadOnlyDictionary<string, PacketRecord>> GetMostRecentPositionPacketsAsync(int limit = 1000, DateTimeOffset? cutoffTime = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets packets from a specific port.
    /// </summary>
    /// <param name="portId">The port ID to filter by.</param>
    /// <param name="limit">Maximum number of packets to retrieve. Defaults to a bounded map history.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of packet records from the specified port.</returns>
    Task<IReadOnlyList<PacketRecord>> GetPacketsByPortAsync(Guid portId, int limit = 500, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves historical packets for a specific callsign, ordered by most recent first.
    /// </summary>
    /// <param name="callsign">The source callsign to query.</param>
    /// <param name="limit">Maximum number of packets to retrieve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A list of packet records ordered by most recent first.</returns>
    Task<IReadOnlyList<PacketRecord>> GetPacketsByCallsignAsync(string callsign, int limit = 500, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves one page of historical packets for a specific callsign, ordered by
    /// most recent first (receipt time, then row id). The <c>(timestamp, id)</c> pair
    /// is a stable cursor: a page never repeats or skips a row, even when several
    /// packets share a timestamp.
    /// </summary>
    /// <param name="callsign">The source callsign to query.</param>
    /// <param name="cursor">
    /// The timestamp and id of the oldest row already shown, or <see langword="null"/>
    /// for the first page.
    /// </param>
    /// <param name="pageSize">Maximum number of packets in the page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A page of packet records ordered by most recent first.</returns>
    Task<IReadOnlyList<PacketRecord>> GetPacketsByCallsignPageAsync(string callsign, PacketPageCursor? cursor = null, int pageSize = 50, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the positions that make up station trails in one bulk query,
    /// ordered newest first. Callers group the results by source callsign.
    /// </summary>
    /// <param name="cutoffTime">Optional cutoff; only packets received at or after this time are returned.</param>
    /// <param name="limit">Maximum number of positions to retrieve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The trail points, ordered by most recent first.</returns>
    Task<IReadOnlyList<PositionTrailPoint>> GetPositionTrailPointsAsync(DateTimeOffset? cutoffTime = null, int limit = 5000, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the most recent object packet per object name.
    /// </summary>
    /// <param name="limit">Maximum number of distinct object names to return.</param>
    /// <param name="cutoffTime">Optional lower bound on receipt time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of object packet records ordered by most recent first.</returns>
    Task<IReadOnlyList<PacketRecord>> GetMostRecentObjectsAsync(int limit = 1000, DateTimeOffset? cutoffTime = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the most recent item packet per item name.
    /// </summary>
    /// <param name="limit">Maximum number of distinct item names to return.</param>
    /// <param name="cutoffTime">Optional lower bound on receipt time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of item packet records ordered by most recent first.</returns>
    Task<IReadOnlyList<PacketRecord>> GetMostRecentItemsAsync(int limit = 1000, DateTimeOffset? cutoffTime = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves historical packets for a specific object or item name, ordered by
    /// most recent first. Matches both object and item reports by name.
    /// </summary>
    /// <param name="name">The object or item name to query.</param>
    /// <param name="limit">Maximum number of packets to retrieve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A list of packet records ordered by most recent first.</returns>
    Task<IReadOnlyList<PacketRecord>> GetPacketsByObjectNameAsync(string name, int limit = 500, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves one page of historical packets for a specific object or item name,
    /// ordered by most recent first (receipt time, then row id). The
    /// <c>(timestamp, id)</c> pair is a stable cursor, so a page never repeats or
    /// skips a row.
    /// </summary>
    /// <param name="name">The object or item name to query.</param>
    /// <param name="cursor">
    /// The timestamp and id of the oldest row already shown, or <see langword="null"/>
    /// for the first page.
    /// </param>
    /// <param name="pageSize">Maximum number of packets in the page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A page of packet records ordered by most recent first.</returns>
    Task<IReadOnlyList<PacketRecord>> GetPacketsByObjectNamePageAsync(string name, PacketPageCursor? cursor = null, int pageSize = 50, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the most recent bulletin packets, ordered newest first.
    /// </summary>
    /// <param name="limit">Maximum number of bulletins to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of bulletin packet records ordered by most recent first.</returns>
    Task<IReadOnlyList<PacketRecord>> GetBulletinsAsync(int limit = 500, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets recent message packets and all pending outbound messages, newest first.
    /// </summary>
    Task<IReadOnlyList<PacketRecord>> GetMessagePacketsAsync(int limit = 500, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the highest retained outbound message number, including rows outside recent history.
    /// </summary>
    Task<int?> GetHighestOutboundMessageNumberAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches for stations (by source callsign) and objects (by object name),
    /// matching the query as a prefix. Returns one hit per distinct match, newest first.
    /// </summary>
    /// <param name="query">The search text. Empty or whitespace returns no results.</param>
    /// <param name="limit">Maximum number of distinct matches to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of matching station or object identities, newest first.</returns>
    Task<IReadOnlyList<StationSearchHit>> SearchStationsAsync(string query, int limit = 100, CancellationToken cancellationToken = default);
}
