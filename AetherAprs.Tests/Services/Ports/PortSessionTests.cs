// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

using AetherAprs.Services.Ports;

using Xunit;

namespace AetherAprs.Tests.Services.Ports;

public sealed class PortSessionTests
{
    [Theory]
    [InlineData(PortSessionState.Stopped, new[] { PortSessionTrigger.Connect })]
    [InlineData(
        PortSessionState.Connecting,
        new[]
        {
            PortSessionTrigger.Connected,
            PortSessionTrigger.Faulted,
            PortSessionTrigger.Disconnect
        })]
    [InlineData(
        PortSessionState.Connected,
        new[] { PortSessionTrigger.Faulted, PortSessionTrigger.Disconnect })]
    [InlineData(
        PortSessionState.Degraded,
        new[] { PortSessionTrigger.Connect, PortSessionTrigger.Disconnect })]
    public void PermittedTriggers_DescribeTheDeclaredTable(
        PortSessionState state,
        PortSessionTrigger[] expected)
    {
        IReadOnlyCollection<PortSessionTrigger> triggers = PortSession.PermittedTriggers(state);

        Assert.Equal(
            expected.OrderBy(trigger => trigger).ToArray(),
            triggers.OrderBy(trigger => trigger).ToArray());
    }

    [Fact]
    public void TryFire_IllegalTrigger_KeepsTheStateAndReportsIt()
    {
        List<(PortSessionState State, PortSessionTrigger Trigger)> reported = [];

        bool applied = PortSession.TryFire(
            PortSessionState.Stopped,
            PortSessionTrigger.Faulted,
            out PortSessionState next,
            (state, trigger) => reported.Add((state, trigger)));

        Assert.False(applied);
        Assert.Equal(PortSessionState.Stopped, next);
        Assert.Equal((PortSessionState.Stopped, PortSessionTrigger.Faulted), Assert.Single(reported));
    }

    [Fact]
    public void TryFire_LegalTrigger_ReturnsTheNextStateWithoutReporting()
    {
        bool reported = false;

        bool applied = PortSession.TryFire(
            PortSessionState.Connecting,
            PortSessionTrigger.Connected,
            out PortSessionState next,
            (_, _) => reported = true);

        Assert.True(applied);
        Assert.False(reported);
        Assert.Equal(PortSessionState.Connected, next);
    }

    [Fact]
    public void Fire_IllegalTrigger_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            PortSession.Fire(PortSessionState.Stopped, PortSessionTrigger.Connected));
    }

    [Fact]
    public void IsLive_CoversEveryStateThatStillHasWork()
    {
        Assert.False(PortSession.IsLive(PortSessionState.Stopped));
        Assert.True(PortSession.IsLive(PortSessionState.Connecting));
        Assert.True(PortSession.IsLive(PortSessionState.Connected));
        Assert.True(PortSession.IsLive(PortSessionState.Degraded));
    }
}
