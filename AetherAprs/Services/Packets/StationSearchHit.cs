// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Models.Aprs;

namespace AetherAprs.Services.Packets;

/// <summary>
/// One distinct match for a station or object search.
/// </summary>
/// <remarks>
/// The search list only needs an identity and a display name. Returning packets
/// made every keystroke read up to ten times the requested results in full,
/// including raw frames and owned report types the list never shows.
/// </remarks>
/// <param name="SourceBase">The reporting station's base callsign.</param>
/// <param name="SourceSsid">The reporting station's SSID.</param>
/// <param name="ObjectName">
/// The object name when the match is an object report; <see langword="null"/> for a
/// station match.
/// </param>
public sealed record StationSearchHit(
    string SourceBase,
    AprsSsid SourceSsid,
    string? ObjectName);
