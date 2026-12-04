// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Modems.Fx25;

/// <summary>
/// The FX.25 transport formats this receiver understands (ADR-0013). Each member's
/// numeric value is the correlation-tag number the FX.25 specification assigns to that
/// format, so the number a frame carries is the number stored here and reordering the
/// members can never change what a tag means.
/// </summary>
/// <remarks>
/// The number in the member name is the payload and parity byte count, and those counts
/// are data in the correlation-tag table (<see cref="Fx25CorrelationTag"/>), never a
/// branch. The tag itself is the wire identity; this enum is the name a caller uses for it.
/// </remarks>
public enum Fx25BlockSize
{
    /// <summary>Full-length format: 239 payload bytes protected by 16 parity bytes.</summary>
    Data239Check16 = 0x01,

    /// <summary>Shortened format: 128 payload bytes protected by 16 parity bytes.</summary>
    Data128Check16 = 0x02,

    /// <summary>Shortened format: 64 payload bytes protected by 16 parity bytes.</summary>
    Data64Check16 = 0x03,

    /// <summary>Shortest format: 32 payload bytes protected by 16 parity bytes.</summary>
    Data32Check16 = 0x04,

    /// <summary>Full-length format: 223 payload bytes protected by 32 parity bytes.</summary>
    Data223Check32 = 0x05,

    /// <summary>Shortened format: 128 payload bytes protected by 32 parity bytes.</summary>
    Data128Check32 = 0x06,

    /// <summary>Shortened format: 64 payload bytes protected by 32 parity bytes.</summary>
    Data64Check32 = 0x07,

    /// <summary>Shortened format: 32 payload bytes protected by 32 parity bytes.</summary>
    Data32Check32 = 0x08,

    /// <summary>Full-length format: 191 payload bytes protected by 64 parity bytes.</summary>
    Data191Check64 = 0x09,

    /// <summary>Shortened format: 128 payload bytes protected by 64 parity bytes.</summary>
    Data128Check64 = 0x0A,

    /// <summary>Shortened format: 64 payload bytes protected by 64 parity bytes.</summary>
    Data64Check64 = 0x0B,
}
