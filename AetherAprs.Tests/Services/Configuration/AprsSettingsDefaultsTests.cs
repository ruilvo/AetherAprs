// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration.Settings;
using AetherAprs.Models.Aprs;

using Xunit;

namespace AetherAprs.Tests.Services.Configuration;

/// <summary>
/// Guards the defaults a fresh install starts from, and the validation that keeps
/// a nonsense value from reaching the serializer.
/// </summary>
public sealed class AprsSettingsDefaultsTests
{
    [Fact]
    public void PositionFormat_DefaultsToUncompressed()
    {
        // A new station must emit a report every client can read without opting in
        // to base-91 or Mic-E.
        Assert.Equal(PositionFormat.Uncompressed, new AprsSettings().PositionFormat);
        Assert.Equal(PositionFormat.Uncompressed, AprsSettings.DefaultPositionFormat);
    }

    [Theory]
    [InlineData(PositionFormat.Uncompressed)]
    [InlineData(PositionFormat.Compressed)]
    [InlineData(PositionFormat.MicE)]
    public void PositionFormat_AcceptsEveryDefinedValue(PositionFormat format)
    {
        AprsSettings settings = new() { PositionFormat = format };

        Assert.Equal(format, settings.PositionFormat);
    }

    [Fact]
    public void PositionFormat_RejectsAnUndefinedValue()
    {
        // The serializer's default branch would otherwise emit an uncompressed
        // report the operator never chose, with the wrong precision.
        Assert.Throws<ArgumentOutOfRangeException>(
            () => _ = new AprsSettings { PositionFormat = (PositionFormat)99 });
    }
}
