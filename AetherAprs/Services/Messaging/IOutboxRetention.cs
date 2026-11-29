// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.Services.Messaging;

/// <summary>
/// What one retention sweep of the durable outbox did.
/// </summary>
/// <param name="ExpiredMessages">Open messages past their deadline that were marked expired.</param>
/// <param name="RemovedMessages">Terminal messages deleted because they are past the window.</param>
public sealed record OutboxRetentionResult(int ExpiredMessages, int RemovedMessages);

/// <summary>
/// Retention for the durable outbox. The outbox owns the delivery state of every
/// outbound message, so it is also the thing that decides how long that state is
/// kept: a history row keeps its outcome exactly as long as the durable record it
/// joins on exists.
/// </summary>
public interface IOutboxRetention
{
    /// <summary>
    /// Expires open work that is past its deadline, then deletes the terminal rows
    /// updated before <paramref name="cutoff"/>.
    /// </summary>
    /// <param name="asOf">
    /// The instant the sweep decides for, from the owner's clock rather than the
    /// database's, so a deferred sweep cannot expire work against a later clock.
    /// </param>
    /// <param name="cutoff">Terminal rows updated before this instant are deleted.</param>
    /// <param name="cancellationToken">Abandons the sweep.</param>
    Task<OutboxRetentionResult> SweepAsync(
        DateTimeOffset asOf,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default);
}
