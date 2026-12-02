// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Services.Ports;

/// <summary>
/// What the session machinery observes for one port right now.
/// </summary>
/// <remarks>
/// This is the only liveness vocabulary shared between the manager that owns the
/// modem session and the coordinator that owns supervision. A caller that needs to
/// know whether a port is usable asks for this value instead of deriving the answer
/// from a session field, a generation counter or a start result.
/// </remarks>
public enum PortSessionLiveness
{
    /// <summary>No session is installed; the port is not running.</summary>
    NotRunning = 0,

    /// <summary>A session is installed and able to send.</summary>
    Live = 1,

    /// <summary>
    /// A session is still installed, but a stop is draining sends and tearing it
    /// down. It is no longer live and it is not yet free to start again.
    /// </summary>
    Stopping = 2
}
