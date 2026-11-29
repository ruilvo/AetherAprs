// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Aprs.Packets;

namespace AetherAprs.Services.Packets;

/// <summary>
/// Describes a write that failed because the SQLite volume ran out of room or
/// hit an I/O limit.
/// </summary>
/// <param name="operation">The storage operation that failed.</param>
/// <param name="exception">The provider exception that reported the pressure.</param>
public sealed class StoragePressureEventArgs(string operation, Exception exception) : EventArgs
{
    /// <summary>Gets the storage operation that failed.</summary>
    public string Operation { get; } = operation;

    /// <summary>Gets the provider exception that reported the pressure.</summary>
    public Exception Exception { get; } = exception;
}

/// <summary>
/// Persists the APRS packet history. Delivery state for an outbound message
/// belongs to the durable outbox, not to the history row.
/// </summary>
public interface IPacketStorageService
{
    /// <summary>Stores a received or transmitted packet.</summary>
    Task StorePacketAsync(AprsPacket packet, Guid? portId, bool isOutbound = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the single history row of a logical outbound message the first time
    /// it is transmitted. Later attempts find the row by
    /// <paramref name="logicalId"/> and leave it alone: the outbox owns what
    /// happens to the message after the first attempt.
    /// </summary>
    /// <param name="packet">The message being transmitted.</param>
    /// <param name="portId">The port the first attempt used.</param>
    /// <param name="logicalId">The durable identity the row joins on.</param>
    /// <param name="cancellationToken">Abandons the write.</param>
    Task RecordOutboundMessageAsync(
        MessagePacket packet,
        Guid? portId,
        Guid logicalId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes packets beyond the configured retention limits. Failures are returned
    /// as a result instead of being swallowed, so callers can report them.
    /// </summary>
    Task<PacketRetentionResult> CleanupOldPacketsAsync(CancellationToken cancellationToken = default);

    /// <summary>Raised after a newly stored packet is committed.</summary>
    event EventHandler? PacketStored;

    /// <summary>
    /// Raised when a write fails because the volume is full or read-only, so
    /// callers and diagnostics can report pressure instead of a generic error.
    /// </summary>
    event EventHandler<StoragePressureEventArgs>? StoragePressureDetected;
}
