// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Messaging;

namespace AetherAprs.Services.Messaging;

/// <summary>
/// Durable outbound message commands: enqueue, attempt updates, ACK/REJ
/// transitions, expiry and cleanup. The implementation serializes every write
/// and raises <see cref="MessageCommitted"/> only after the commit.
/// </summary>
public interface IMessageCommands
{
    /// <summary>Raised once per committed change, after the transaction.</summary>
    event EventHandler<OutboxMessageChangedEventArgs>? MessageCommitted;

    /// <summary>
    /// Inserts the logical message if it is new, otherwise returns the existing
    /// record. The wire number is reserved in the same transaction when one is
    /// free; a message without a number is queued instead of reusing an active one.
    /// </summary>
    Task<OutboxEnqueueResult> EnqueueAsync(OutboxMessageDraft draft, CancellationToken cancellationToken = default);

    /// <summary>Records one transmission attempt against an open message.</summary>
    Task<OutboxTransitionResult> RecordAttemptAsync(
        Guid id,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the ports the last attempt went out on, so the conversation can show
    /// every route that carried the message instead of only the first one.
    /// </summary>
    Task<OutboxTransitionResult> RecordRouteAsync(
        Guid id,
        IReadOnlyList<Guid> portIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels an open message: it stops retrying and stops waiting for an
    /// acknowledgment. A message that already resolved is reported as such.
    /// </summary>
    Task<OutboxTransitionResult> CancelAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Reserves a wire number for a queued message once one is free.</summary>
    /// <param name="id">The logical message identity.</param>
    /// <param name="nextAttemptAt">When the next transmission attempt is due.</param>
    /// <param name="asOf">
    /// The instant the decision is made for. The caller captures it when it decides
    /// to act; reading the clock inside the command would let a queued write observe
    /// a later instant than the pass that scheduled it.
    /// </param>
    /// <param name="cancellationToken">Abandons the write.</param>
    Task<OutboxTransitionResult> TryReserveNumberAsync(
        Guid id,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies an ACK, REJ or terminal status to the open message with the given
    /// logical identity. Terminal state never regresses, and a late outcome for a
    /// message that is no longer open is reported as such instead of being applied
    /// to whatever row now holds the same wire number.
    /// </summary>
    Task<OutboxTransitionResult> ApplyDeliveryOutcomeAsync(
        Guid id,
        MessageDeliveryStatus outcome,
        CancellationToken cancellationToken = default);

    /// <summary>Marks open messages past their expiry as expired and frees their numbers.</summary>
    /// <param name="asOf">
    /// The instant the decision is made for. See <see cref="TryReserveNumberAsync"/>.
    /// </param>
    /// <param name="cancellationToken">Abandons the write.</param>
    Task<IReadOnlyList<OutboxMessageSnapshot>> ExpireAsync(
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default);
}

/// <summary>Read-side access to the durable outbound message records.</summary>
public interface IMessageQueries
{
    /// <summary>
    /// Open messages that have not expired, newest first. The limit keeps a
    /// pathological backlog from being materialized in one read; the oldest open
    /// work is the work that expires first, so it is the part that must not be lost,
    /// and callers pass a limit large enough for the retry window.
    /// </summary>
    Task<IReadOnlyList<OutboxMessageSnapshot>> GetOpenAsync(
        int limit = 500,
        CancellationToken cancellationToken = default);

    /// <summary>Looks up one message by its logical identity.</summary>
    Task<OutboxMessageSnapshot?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Looks up several messages by logical identity, skipping unknown ids.</summary>
    Task<IReadOnlyList<OutboxMessageSnapshot>> GetByIdsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken = default);
}
