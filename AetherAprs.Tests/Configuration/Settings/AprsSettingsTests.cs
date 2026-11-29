// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;
using AetherAprs.Configuration.Settings;
using AetherAprs.Models.Aprs;

using Xunit;

namespace AetherAprs.Tests.Configuration.Settings;

public sealed class AprsSettingsTests
{
    [Fact]
    public void Callsign_Empty_IsRejected()
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentException>(() =>
        {
            _ = settings with { Callsign = string.Empty };
        });
    }

    [Theory]
    [InlineData("TOOLONG7")]
    [InlineData("N0-CALL")]
    [InlineData("N0 CALL")]
    public void Callsign_Invalid_IsRejected(string callsign)
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentException>(() =>
        {
            _ = settings with { Callsign = callsign };
        });
    }

    [Fact]
    public void Callsign_IsUppercased()
    {
        AprsSettings settings = new();

        AprsSettings updated = settings with { Callsign = "ct7alw" };

        Assert.Equal("CT7ALW", updated.Callsign);
    }

    [Fact]
    public void Ssid_Undefined_IsRejected()
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = settings with { Ssid = (AprsSsid)200 };
        });
    }

    [Fact]
    public void SymbolCode_Undefined_IsRejected()
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = settings with { SymbolCode = (SymbolCode)1 };
        });
    }

    [Fact]
    public void SymbolOverlay_Undefined_IsRejected()
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = settings with { SymbolOverlay = (SymbolCode)1 };
        });
    }

    [Fact]
    public void Update_LeavesTheOriginalSnapshotUnchanged()
    {
        AprsSettings settings = new();

        AprsSettings updated = settings with { Callsign = "CT7ALW" };

        Assert.Equal("N0CALL", settings.Callsign);
        Assert.Equal("CT7ALW", updated.Callsign);
    }

    [Fact]
    public void ForwardingGates_DefaultToOff()
    {
        AprsSettings settings = new();

        Assert.False(settings.EnableDigipeater);
        Assert.False(settings.EnableAprsIsToRfGate);
        Assert.False(settings.EnableRfToAprsIsGate);
        Assert.Null(settings.AprsIsToRfAllowlist);
    }

    [Fact]
    public void ForwardingGates_KeepExplicitlySavedValues()
    {
        AprsSettings settings = new()
        {
            EnableDigipeater = true,
            EnableAprsIsToRfGate = true,
            EnableRfToAprsIsGate = true,
            AprsIsToRfAllowlist = "N0CALL",
        };

        Assert.True(settings.EnableDigipeater);
        Assert.True(settings.EnableAprsIsToRfGate);
        Assert.True(settings.EnableRfToAprsIsGate);
        Assert.Equal("N0CALL", settings.AprsIsToRfAllowlist);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void CustomDisplayTimeRangeHours_OutOfRange_IsRejected(int hours)
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = settings with { CustomDisplayTimeRangeHours = hours };
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(21)]
    public void MessageMaxRetries_OutOfRange_IsRejected(int retries)
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = settings with { MessageMaxRetries = retries };
        });
    }

    [Theory]
    [InlineData(4)]
    [InlineData(301)]
    public void MessageRetryTimeoutSeconds_OutOfRange_IsRejected(int seconds)
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = settings with { MessageRetryTimeoutSeconds = seconds };
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1441)]
    public void MessageExpiryMinutes_OutOfRange_IsRejected(int minutes)
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = settings with { MessageExpiryMinutes = minutes };
        });
    }

    [Fact]
    public void MessageDefaults_AreTheValuesTheRetryLoopUses()
    {
        AprsSettings settings = new();

        Assert.Equal(3, settings.MessageMaxRetries);
        Assert.Equal(30, settings.MessageRetryTimeoutSeconds);
        Assert.Equal(15, settings.MessageExpiryMinutes);
    }

    [Theory]
    [InlineData("NOT A HOP")]
    [InlineData("WIDE1-1,WIDE2-1,WIDE2-1,WIDE2-1,WIDE2-1,WIDE2-1,WIDE2-1,WIDE2-1,WIDE2-1")]
    public void DigipeaterPath_Invalid_IsRejected(string path)
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentException>(() =>
        {
            _ = settings with { DigipeaterPath = path };
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("WIDE1-1,WIDE2-1")]
    [InlineData("WIDE1-1*,WIDE2-1")]
    public void DigipeaterPath_Valid_IsAccepted(string? path)
    {
        AprsSettings settings = new();

        AprsSettings updated = settings with { DigipeaterPath = path };

        Assert.Equal(path, updated.DigipeaterPath);
    }

    [Fact]
    public void BeaconComment_LongerThanTheAprsLimit_IsRejected()
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentException>(() =>
        {
            _ = settings with { BeaconComment = new string('x', 44) };
        });
    }

    [Fact]
    public void BeaconComment_AtTheAprsLimit_IsAccepted()
    {
        AprsSettings settings = new();
        string comment = new('x', 43);

        AprsSettings updated = settings with { BeaconComment = comment };

        Assert.Equal(comment, updated.BeaconComment);
    }

    [Fact]
    public void DisplayTimeRange_Undefined_IsRejected()
    {
        AprsSettings settings = new();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = settings with { DisplayTimeRange = (PacketDisplayTimeRange)99 };
        });
    }
}
