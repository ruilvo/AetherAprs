// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.Services.Maintenance;

/// <summary>
/// The independent categories of locally stored data an operator may clear.
/// </summary>
/// <remarks>
/// Each category owns a disjoint set of rows so a clear never removes data that
/// belongs to another category. Pending outbound messages are the only shared
/// case: their packet-history rows are protected until the durable work is
/// cleared or resolved.
/// </remarks>
public enum LocalDataCategory
{
    /// <summary>Stored packet history, excluding message packets.</summary>
    PacketHistory,

    /// <summary>Stored message history, excluding pending outbound work.</summary>
    Messages,

    /// <summary>Durable outbound message work that is still open.</summary>
    PendingOutbound,

    /// <summary>Cached offline map tiles (offline packages).</summary>
    OfflineMapTiles,

    /// <summary>The bounded in-memory diagnostic event log.</summary>
    Diagnostics,

    /// <summary>Packet history, messages, outbound work and cached map tiles together.</summary>
    AllData
}

/// <summary>
/// The outcome of one clear action.
/// </summary>
/// <param name="Category">The category that was cleared.</param>
/// <param name="RemovedRows">How many rows or events the clear removed.</param>
public sealed record LocalDataClearResult(LocalDataCategory Category, int RemovedRows);

/// <summary>
/// The outcome of compacting the database file.
/// </summary>
/// <param name="SizeBeforeBytes">The database size, including its log, before compaction.</param>
/// <param name="SizeAfterBytes">The database size, including its log, after compaction.</param>
public sealed record DatabaseCompactionResult(long SizeBeforeBytes, long SizeAfterBytes);

/// <summary>
/// Clears one category of local data at a time so an operator can delete packet
/// history, messages, pending outbound work, offline packages or diagnostics
/// independently.
/// </summary>
/// <remarks>
/// Confirmation is a presentation concern: callers ask the operator and then call
/// the matching method. The returned result carries the row count that belongs in
/// the confirmation feedback.
/// </remarks>
public interface ILocalDataMaintenanceService
{
    /// <summary>
    /// Raised after a clear has committed, so views that render the cleared data
    /// without reloading on their own (the map) can drop it.
    /// </summary>
    event EventHandler<LocalDataClearResult>? DataCleared;

    /// <summary>Removes stored packet history except message packets.</summary>
    /// <param name="cancellationToken">Cancels the clear.</param>
    /// <returns>How many packet rows were removed.</returns>
    Task<LocalDataClearResult> ClearPacketHistoryAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes stored message history. Pending outbound message rows stay until
    /// their durable work is cleared or resolved.
    /// </summary>
    /// <param name="cancellationToken">Cancels the clear.</param>
    /// <returns>How many packet rows were removed.</returns>
    Task<LocalDataClearResult> ClearMessagesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes open durable outbound work together with the packet-history rows
    /// that represent it, so a cleared message is never retried or left shown as
    /// pending.
    /// </summary>
    /// <param name="cancellationToken">Cancels the clear.</param>
    /// <returns>How many packet and outbox rows were removed.</returns>
    Task<LocalDataClearResult> ClearPendingOutboundAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes every cached offline map tile.</summary>
    /// <param name="cancellationToken">Cancels the clear.</param>
    /// <returns>How many tile rows were removed.</returns>
    Task<LocalDataClearResult> ClearOfflineMapTilesAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes the bounded diagnostic event log.</summary>
    /// <returns>How many diagnostic events were removed.</returns>
    LocalDataClearResult ClearDiagnostics();

    /// <summary>
    /// Removes every packet, message, outbox row and cached map tile. Settings,
    /// ports and beacon configuration are kept. Pending outbound messages are
    /// removed too, so none of them will be sent.
    /// </summary>
    /// <param name="cancellationToken">Cancels the clear.</param>
    /// <returns>How many rows were removed.</returns>
    Task<LocalDataClearResult> ClearAllDataAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Measures the database file together with its write-ahead log. Deleted rows
    /// leave the file as large as it was until it is compacted.
    /// </summary>
    /// <param name="cancellationToken">Cancels the measurement.</param>
    /// <returns>The size in bytes, or 0 when the file cannot be found.</returns>
    Task<long> GetDatabaseSizeBytesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Rewrites the database file so the space freed by cleared data is returned to
    /// the device. No data is removed.
    /// </summary>
    /// <param name="cancellationToken">Cancels the compaction.</param>
    /// <returns>The size before and after.</returns>
    Task<DatabaseCompactionResult> CompactDatabaseAsync(CancellationToken cancellationToken = default);
}
