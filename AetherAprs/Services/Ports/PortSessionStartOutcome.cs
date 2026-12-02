// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Services.Ports;

/// <summary>Outcome of a request to start a port's modem session.</summary>
/// <remarks>
/// The numbers are the contract: a caller that records the outcome keeps reading the
/// same member even if the declaration order changes. A refusal to do work
/// (<see cref="AlreadyRunning"/>) is not success; a caller that needs liveness asks
/// <see cref="IPortSessionManager"/>.
/// </remarks>
public enum PortSessionStartOutcome
{
    /// <summary>A new session was created and its modem started.</summary>
    Started = 1,

    /// <summary>The port already had a running session; nothing was created.</summary>
    AlreadyRunning = 2,

    /// <summary>Starting was cancelled before the modem became usable.</summary>
    Cancelled = 3,

    /// <summary>The modem or its transport failed to start.</summary>
    Failed = 4
}
