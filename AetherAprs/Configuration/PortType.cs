// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Configuration;

/// <summary>
/// The closed set of port settings a configuration can carry.
/// </summary>
/// <remarks>
/// The numeric values are explicit because the type is persisted and transmitted;
/// a member may never be reordered without changing the stored meaning. The port
/// record stores the stable string form produced by
/// <see cref="Data.Mappers.PortRecordMapper"/>, and that mapper is the only place
/// allowed to translate between the two.
/// </remarks>
public enum PortType
{
    /// <summary>An APRS-IS server connection.</summary>
    AprsIs = 1,

    /// <summary>A KISS TNC over TCP, Bluetooth Classic SPP or Bluetooth LE.</summary>
    Kiss = 2,

    /// <summary>An AFSK soundcard modem.</summary>
    Afsk = 3,

    /// <summary>An Icom radio reached over its own network (or, later, USB) link.</summary>
    Icom = 4
}
