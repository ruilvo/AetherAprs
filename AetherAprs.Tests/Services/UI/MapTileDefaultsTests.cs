// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Services.UI;

using BruTile;
using BruTile.Cache;
using BruTile.Web;

using Mapsui.Layers;
using Mapsui.Tiling.Layers;

using Xunit;

namespace AetherAprs.Tests.Services.UI;

public sealed class MapTileDefaultsTests
{
    [Fact]
    public void OsmUrlTemplate_BuildsFromTheSingleHostConstant()
    {
        Assert.Equal(
            $"{MapTileDefaults.OsmTileHost}/{{z}}/{{x}}/{{y}}.png",
            MapTileDefaults.OsmUrlTemplate);
    }

    [Fact]
    public void UserAgent_IdentifiesTheApplication()
    {
        Assert.StartsWith("AetherAprs/", MapTileDefaults.UserAgent, System.StringComparison.Ordinal);
    }

    [Fact]
    public void CreateOnlineLayer_ReturnsTheOsmTileLayer()
    {
        ILayer layer = MapTileDefaults.CreateOnlineLayer();

        TileLayer tileLayer = Assert.IsType<TileLayer>(layer);
        Assert.Equal("OpenStreetMap", tileLayer.Name);
        Assert.IsType<HttpTileSource>(tileLayer.TileSource);
    }

    [Fact]
    public void CreateOnlineLayer_WithACache_UsesItInsteadOfDownloadingEveryTile()
    {
        RecordingTileCache cache = new();

        TileLayer tileLayer = Assert.IsType<TileLayer>(MapTileDefaults.CreateOnlineLayer(cache));

        HttpTileSource source = Assert.IsType<HttpTileSource>(tileLayer.TileSource);
        Assert.Same(cache, source.PersistentCache);
    }

    private sealed class RecordingTileCache : IPersistentCache<byte[]>
    {
        public void Add(TileIndex index, byte[] tile)
        {
        }

        public void Remove(TileIndex index)
        {
        }

        public byte[]? Find(TileIndex index) => null;
    }
}
