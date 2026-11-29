// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;
using AetherAprs.Configuration.Settings;

using Xunit;

namespace AetherAprs.Tests.Configuration.Settings;

public sealed class MapSettingsTests
{
    [Fact]
    public void MbTilesFilePath_DefaultsToEmpty()
    {
        MapSettings settings = new();

        Assert.Equal(string.Empty, settings.MbTilesFilePath);
    }

    [Fact]
    public void MbTilesFilePath_NullBecomesEmpty()
    {
        MapSettings settings = new() { MbTilesFilePath = null! };

        Assert.Equal(string.Empty, settings.MbTilesFilePath);
    }

    [Fact]
    public void MbTilesFilePath_ValidPathIsAccepted()
    {
        MapSettings settings = new() { MbTilesFilePath = "/data/portugal.mbtiles" };

        Assert.Equal("/data/portugal.mbtiles", settings.MbTilesFilePath);
    }

    [Theory]
    [InlineData("bad\0path.mbtiles")]
    [InlineData("bad\tpath.mbtiles")]
    public void MbTilesFilePath_InvalidCharacter_IsRejected(string path)
    {
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new MapSettings { MbTilesFilePath = path };
        });
    }

    [Fact]
    public void MbTilesFilePath_LongerThanTheLimit_IsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new MapSettings { MbTilesFilePath = new string('x', 261) };
        });
    }

    [Fact]
    public void TileSource_Undefined_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = new MapSettings { TileSource = (TileSourceType)99 };
        });
    }
}
