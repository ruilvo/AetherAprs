// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using BruTile;
using BruTile.Cache;
using BruTile.Predefined;
using BruTile.Web;

using Mapsui.Layers;
using Mapsui.Tiling.Layers;

namespace AetherAprs.Services.UI;

/// <summary>
/// The one declaration of the public tile service this application talks to: its
/// identifier, its URL shape, its attribution and the deepest zoom it publishes.
/// </summary>
/// <remarks>
/// The map layer and the offline package downloader must fetch from the same host
/// with the same identity, so both read these values instead of repeating them. The
/// user agent is not cosmetic: OpenStreetMap blocks requests that identify nothing
/// (see their tile usage policy), and a second copy of the string is a second place
/// it can drift.
/// </remarks>
public static class MapTileDefaults
{
    /// <summary>The identity every tile request to OpenStreetMap carries.</summary>
    public const string UserAgent = "AetherAprs/1.0 (+https://github.com/ruilvo/AetherAprs)";

    /// <summary>The tile service the online map and the offline downloader share.</summary>
    public const string OsmTileHost = "https://tile.openstreetmap.org";

    /// <summary>The zoom/column/row template BruTile expands.</summary>
    public const string OsmUrlTemplate = $"{OsmTileHost}/{{z}}/{{x}}/{{y}}.png";

    /// <summary>
    /// The deepest zoom level the service publishes, so a region download cannot ask
    /// for a level that does not exist.
    /// </summary>
    public const int MaximumZoomLevel = 19;

    private static readonly Attribution OsmAttribution =
        new("© OpenStreetMap contributors", "https://www.openstreetmap.org/copyright");

    /// <summary>
    /// Builds the online OpenStreetMap layer.
    /// </summary>
    /// <param name="persistentCache">
    /// Where fetched tiles are kept between runs, or <see langword="null"/> to keep
    /// them in memory only.
    /// </param>
    /// <returns>The tile layer the map draws underneath every overlay.</returns>
    public static ILayer CreateOnlineLayer(IPersistentCache<byte[]>? persistentCache = null)
    {
        HttpTileSource source = new(
            new GlobalSphericalMercator(),
            OsmUrlTemplate,
            name: "OpenStreetMap",
            persistentCache: persistentCache,
            attribution: OsmAttribution,
            configureHttpRequestMessage: static request =>
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent));

        return new TileLayer(source) { Name = "OpenStreetMap" };
    }
}
