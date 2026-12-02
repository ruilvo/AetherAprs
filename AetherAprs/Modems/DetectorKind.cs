// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Modems;

/// <summary>
/// How a modem recovers the symbol stream from the received signal. The values are
/// persisted inside the mode profile (ADR-0007), so they are explicit.
/// </summary>
public enum DetectorKind
{
    /// <summary>A single-frequency correlator over one symbol window (Bell 202, ADR-0003).</summary>
    Correlator = 1,

    /// <summary>A phase-difference frequency discriminator followed by a slicer (HF 300 and G3RUH).</summary>
    Discriminator = 2,
}
