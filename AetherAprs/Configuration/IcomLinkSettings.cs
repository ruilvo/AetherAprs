// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Configuration;

/// <summary>
/// Marker interface for Icom link-specific settings (ADR-0020).
/// </summary>
/// <remarks>
/// The link says <em>how to reach</em> the radio, never what the radio can do:
/// model capability and quirks belong to a descriptor (ADR-0021), and credentials
/// are held by <see cref="IcomSettings"/> itself (ADR-0024). This mirrors
/// <see cref="IKissTransportSettings"/> deliberately — a second hierarchy with a
/// different shape for the same concept would be the duplication this design removes.
/// </remarks>
public interface IIcomLinkSettings
{
    /// <summary>Creates an independent copy of these link settings.</summary>
    IIcomLinkSettings Clone();
}
