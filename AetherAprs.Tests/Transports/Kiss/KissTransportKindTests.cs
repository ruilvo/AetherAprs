// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;
using AetherAprs.Transports.Kiss;

using Xunit;

namespace AetherAprs.Tests.Transports.Kiss;

/// <summary>
/// Pins the persisted numeric values of <see cref="KissTransportKind"/> and the
/// resolver's closed set. A transport kind travels inside connection-progress
/// records, so reordering a member must fail here rather than change what an
/// already-recorded report means. A settings type the resolver does not know must
/// fail loudly instead of being absorbed as <see cref="KissTransportKind.Unknown"/>.
/// </summary>
public sealed class KissTransportKindTests
{
    [Theory]
    [InlineData(KissTransportKind.Unknown, 0)]
    [InlineData(KissTransportKind.Tcp, 1)]
    [InlineData(KissTransportKind.BluetoothClassicSpp, 2)]
    [InlineData(KissTransportKind.BluetoothLe, 3)]
    public void EveryTransportKind_HasAnExplicitNumericValue(
        KissTransportKind kind,
        int expected) =>
        Assert.Equal(expected, (int)kind);

    [Fact]
    public void EveryTransportSettings_ResolvesToItsKind()
    {
        Assert.Equal(
            KissTransportKind.Tcp,
            KissTransportKindResolver.FromSettings(new TcpKissTransportSettings()));
        Assert.Equal(
            KissTransportKind.BluetoothClassicSpp,
            KissTransportKindResolver.FromSettings(new BluetoothClassicKissTransportSettings()));
        Assert.Equal(
            KissTransportKind.BluetoothLe,
            KissTransportKindResolver.FromSettings(new BluetoothLeKissTransportSettings()));

        // No transport configured yet is the one honest use of Unknown.
        Assert.Equal(
            KissTransportKind.Unknown,
            KissTransportKindResolver.FromSettings(null));
    }

    [Fact]
    public void AnUnknownSettingsType_Throws()
    {
        UnclassifiedTransportSettings settings = new();

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => KissTransportKindResolver.FromSettings(settings));

        Assert.Equal("settings", exception.ParamName);
    }

    private sealed class UnclassifiedTransportSettings : IKissTransportSettings
    {
        public IKissTransportSettings Clone() => this;
    }
}
