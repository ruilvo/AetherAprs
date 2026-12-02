// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Services.Ports;

using Xunit;

namespace AetherAprs.Tests.Seams;

/// <summary>
/// The two registries may never disagree: the session manager owns liveness and the
/// coordinator's state is a projection of that fact, never a second opinion.
/// </summary>
internal static class SeamAssertions
{
    /// <summary>
    /// Asserts that the two real owners agree about whether the port is live.
    /// </summary>
    /// <param name="supervisor">Lifecycle coordinator.</param>
    /// <param name="manager">Session manager holding the liveness fact.</param>
    /// <param name="portId">Port whose liveness is compared.</param>
    public static void AssertPortOwnersAgree(
        IPortSessionSupervisor supervisor,
        IPortSessionManager manager,
        Guid portId)
    {
        ArgumentNullException.ThrowIfNull(supervisor);
        ArgumentNullException.ThrowIfNull(manager);

        PortSessionStatus status = Assert.IsType<PortSessionStatus>(supervisor.FindStatus(portId));
        PortSessionLiveness liveness = manager.GetLiveness(portId);

        Assert.Equal(liveness is PortSessionLiveness.Live, status.State is PortSessionState.Connected);
        Assert.Equal(liveness is PortSessionLiveness.Live, manager.IsRunning(portId));
    }
}
