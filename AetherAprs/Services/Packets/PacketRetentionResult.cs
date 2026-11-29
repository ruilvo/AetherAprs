// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Services.Packets;

/// <summary>
/// Outcome of one packet retention sweep.
/// </summary>
/// <remarks>
/// A sweep that fails must be distinguishable from a sweep that removed nothing,
/// otherwise a permanently failing prune looks exactly like a healthy database and
/// the history grows without bound while the log claims maintenance ran.
/// </remarks>
/// <param name="Succeeded">Whether the sweep completed.</param>
/// <param name="RemovedPackets">Rows deleted by a successful sweep.</param>
/// <param name="Error">The failure, when <paramref name="Succeeded"/> is false.</param>
public sealed record PacketRetentionResult(bool Succeeded, int RemovedPackets, Exception? Error)
{
    /// <summary>A sweep that ran and deleted nothing.</summary>
    public static PacketRetentionResult NothingRemoved { get; } = new(true, 0, null);

    /// <summary>A sweep that ran and deleted <paramref name="removed"/> rows.</summary>
    public static PacketRetentionResult Removed(int removed) => new(true, removed, null);

    /// <summary>A sweep that could not run to completion.</summary>
    public static PacketRetentionResult Failed(Exception error) => new(false, 0, error);
}
