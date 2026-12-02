// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Services.Platform;

using Xunit;

namespace AetherAprs.Tests.Services.Platform;

/// <summary>
/// Pins the one table that says which platform permissions a
/// <see cref="PermissionKind"/> asks for and when its answer counts.
/// </summary>
public sealed class PermissionKindTests
{
    [Fact]
    public void EveryKind_HasARequestShape()
    {
        foreach (PermissionKind kind in Enum.GetValues<PermissionKind>())
        {
            (string[] permissions, PermissionSatisfaction _) =
                PermissionKindMapping.GetRequestShape(kind);

            Assert.NotNull(permissions);

            if (kind == PermissionKind.BatteryOptimization)
            {
                Assert.Empty(permissions);
            }
            else
            {
                Assert.NotEmpty(permissions);
            }
        }
    }

    [Fact]
    public void Location_IsSatisfiedByAny_EverythingElseByAll()
    {
        Assert.Equal(
            PermissionSatisfaction.Any,
            PermissionKindMapping.GetRequestShape(PermissionKind.Location).Satisfaction);

        foreach (PermissionKind kind in Enum.GetValues<PermissionKind>())
        {
            if (kind == PermissionKind.Location)
            {
                continue;
            }

            Assert.Equal(
                PermissionSatisfaction.All,
                PermissionKindMapping.GetRequestShape(kind).Satisfaction);
        }
    }

    [Fact]
    public void EverySatisfaction_HasAnExplicitNumericValue()
    {
        Assert.Equal(1, (int)PermissionSatisfaction.All);
        Assert.Equal(2, (int)PermissionSatisfaction.Any);
    }

    [Fact]
    public void All_NeedsEveryGrantAndAtLeastOneAnswer()
    {
        Assert.True(PermissionKindMapping.IsSatisfied(
            PermissionSatisfaction.All,
            [true, true]));
        Assert.False(PermissionKindMapping.IsSatisfied(
            PermissionSatisfaction.All,
            [true, false]));
        Assert.False(PermissionKindMapping.IsSatisfied(
            PermissionSatisfaction.All,
            []));
    }

    [Fact]
    public void Any_NeedsOneGrant()
    {
        Assert.True(PermissionKindMapping.IsSatisfied(
            PermissionSatisfaction.Any,
            [true, false]));
        Assert.True(PermissionKindMapping.IsSatisfied(
            PermissionSatisfaction.Any,
            [false, true]));
        Assert.False(PermissionKindMapping.IsSatisfied(
            PermissionSatisfaction.Any,
            [false, false]));
        Assert.False(PermissionKindMapping.IsSatisfied(
            PermissionSatisfaction.Any,
            []));
    }
}
