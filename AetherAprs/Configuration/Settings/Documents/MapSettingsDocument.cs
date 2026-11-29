// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Configuration.Settings.Documents;

/// <summary>
/// Mutable binding target for the <c>Map</c> settings section. See
/// <see cref="AppSettingsDocument"/> for why this shape exists.
/// </summary>
/// <remarks>
/// The defaults come from <see cref="MapSettings"/> so the record remains the only
/// declaration of them; a literal here would be the value a partial file actually got.
/// </remarks>
internal sealed class MapSettingsDocument
{
    private static readonly MapSettings _defaults = new();

    public TileSourceType TileSource
    {
        get;
        set => field = SettingsValidation.TileSource(value);
    } = _defaults.TileSource;

    public string MbTilesFilePath
    {
        get;
        set => field = SettingsValidation.MbTilesFilePath(value);
    } = _defaults.MbTilesFilePath;

    public MapSettings ToSettings() => new()
    {
        TileSource = TileSource,
        MbTilesFilePath = MbTilesFilePath,
    };
}
