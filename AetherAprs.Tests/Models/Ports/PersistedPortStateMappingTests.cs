// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Services.Ports;

using Xunit;

namespace AetherAprs.Tests.Models.Ports;

/// <summary>
/// Pins the numeric values of the two session enums. EF Core stores them as
/// integers, so the values that already exist in a database are part of the
/// contract: reordering a member must fail here instead of silently reinterpreting
/// a saved row on the next startup.
/// </summary>
public sealed class PersistedPortStateMappingTests
{
    [Theory]
    [InlineData(PortSessionState.Stopped, 0)]
    [InlineData(PortSessionState.Connecting, 1)]
    [InlineData(PortSessionState.Connected, 2)]
    [InlineData(PortSessionState.Degraded, 3)]
    public void PortSessionState_HasThePersistedValue(PortSessionState state, int expected) =>
        Assert.Equal(expected, (int)state);

    [Theory]
    [InlineData(SessionLifecycleState.Stopped, 0)]
    [InlineData(SessionLifecycleState.Starting, 1)]
    [InlineData(SessionLifecycleState.Running, 2)]
    [InlineData(SessionLifecycleState.Degraded, 3)]
    [InlineData(SessionLifecycleState.Stopping, 4)]
    public void SessionLifecycleState_HasThePersistedValue(
        SessionLifecycleState state,
        int expected) =>
        Assert.Equal(expected, (int)state);
}
