// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Aprs;

using Geo;

namespace AetherAprs.Services.Packets;

/// <summary>
/// One received position along a station's trail.
/// </summary>
/// <remarks>
/// This is the read model the map needs to draw trails. It is deliberately not a
/// packet entity: a trail query returns up to five thousand rows on every map
/// rebuild, and materializing whole packet rows (raw frames, raw info, every owned
/// report type) would read columns nobody uses.
/// </remarks>
/// <param name="Id">The receipt row id, used as a stable tie-breaker.</param>
/// <param name="SourceBase">The reporting station's base callsign.</param>
/// <param name="SourceSsid">The reporting station's SSID.</param>
/// <param name="ReceivedAt">When the packet was received.</param>
/// <param name="Location">The reported coordinate.</param>
public sealed record PositionTrailPoint(
    long Id,
    string SourceBase,
    AprsSsid SourceSsid,
    DateTimeOffset ReceivedAt,
    Coordinate Location);
