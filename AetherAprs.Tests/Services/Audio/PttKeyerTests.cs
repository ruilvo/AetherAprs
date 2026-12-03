// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Audio;

using Xunit;

namespace AetherAprs.Tests.Services.Audio;

/// <summary>
/// Unit tests for <see cref="IPttKeyer"/> implementations and <see cref="PttCapabilities"/>.
/// </summary>
public sealed class PttKeyerTests
{
    [Fact]
    public async Task KeyingTwice_IsIdempotent()
    {
        // Arrange
        NoOpPttKeyer keyer = new();

        // Act
        await keyer.KeyAsync(CancellationToken.None).ConfigureAwait(true);
        await keyer.KeyAsync(CancellationToken.None).ConfigureAwait(true);

        // Assert - should not throw
    }

    [Fact]
    public async Task UnkeyWithoutKey_IsANoOp()
    {
        // Arrange
        NoOpPttKeyer keyer = new();

        // Act
        await keyer.UnkeyAsync(CancellationToken.None).ConfigureAwait(true);

        // Assert - should not throw
    }

    [Fact]
    public void EveryPttMethod_HasAnExplicitNumericValue()
    {
        // Arrange
        PttMethod[] values = Enum.GetValues<PttMethod>();

        // Act & Assert - all enum values have explicit numeric assignments
        Assert.Equal(4, values.Length);
        Assert.Equal(0, (int)PttMethod.None);
        Assert.Equal(1, (int)PttMethod.SpeakerRouting);
        Assert.Equal(2, (int)PttMethod.Cat);
        Assert.Equal(3, (int)PttMethod.Serial);
    }
}
