// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;

namespace AetherAprs.Modems;

/// <summary>
/// The modulation a soundcard port operates. The values are persisted on the port
/// (ADR-0007), so they are explicit and never reordered.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "ADR-0007 names each mode with its numbers so a persisted or logged value is self-describing.")]
public enum ModemMode
{
    /// <summary>Bell 202 AFSK, 1200 baud, 1200/2200 Hz. The APRS voice-channel mode.</summary>
    Bell202_1200 = 1,

    /// <summary>HF AFSK, 300 baud, 1600/1800 Hz.</summary>
    Hf300 = 2,

    /// <summary>G3RUH scrambled baseband FSK, 9600 baud, 4800 Hz deviation.</summary>
    G3Ruh_9600 = 3,
}
