// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Services.Ports;

/// <summary>
/// Result of starting a port session: one closed-set outcome plus the original
/// failure when one occurred, so callers can decide whether to retry, report, or
/// roll back.
/// </summary>
public sealed class PortSessionStartResult
{
    private PortSessionStartResult(
        Guid portId,
        PortSessionStartOutcome outcome,
        Exception? error = null)
    {
        PortId = portId;
        Outcome = outcome;
        Error = error;
    }

    public Guid PortId { get; }

    public PortSessionStartOutcome Outcome { get; }

    /// <summary>The original failure or cancellation, when the start did not succeed.</summary>
    public Exception? Error { get; }

    public static PortSessionStartResult Started(Guid portId) =>
        new(portId, PortSessionStartOutcome.Started);

    public static PortSessionStartResult AlreadyRunning(Guid portId) =>
        new(portId, PortSessionStartOutcome.AlreadyRunning);

    public static PortSessionStartResult Cancelled(Guid portId, Exception error) =>
        new(portId, PortSessionStartOutcome.Cancelled, error);

    public static PortSessionStartResult Failed(Guid portId, Exception error) =>
        new(portId, PortSessionStartOutcome.Failed, error);
}
