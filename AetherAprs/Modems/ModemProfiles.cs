// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems;

/// <summary>
/// The single home of each mode's parameters (ADR-0007). Adding a mode means adding a
/// row here, never a branch in the modem.
/// </summary>
public static class ModemProfiles
{
    private static readonly ModemProfile Bell2021200 = new(
        ModemMode.Bell202_1200,
        BaudRate.From(1200),
        Hertz.From(1200.0),
        Hertz.From(2200.0),
        Hertz.Zero,
        scrambled: false,
        DetectorKind.Correlator,
        SampleRate.FromDevice(8000));

    /// <summary>
    /// HF APRS: the 30 m calling-channel mode (ADR-0015).
    /// </summary>
    /// <remarks>
    /// Modulation index ≈ 0.67 (below the coherent separation point), so a one-bit tone pair
    /// is not orthogonal. ADR-0015 proposed a frequency discriminator for this reason and
    /// T-046 built one; measured on the defined channel (T-049), the discriminator's
    /// half-symbol-averaged soft value is too slow a ramp for the shared symbol-timing loop
    /// at 300 baud and decodes nothing, while the correlator on the same 200 Hz tone pair
    /// meets the HF bar within a narrower tuning window. The mode therefore ships on the
    /// correlator, and the offset tolerance is documented as ±40 Hz (ADR-0015 Consequences).
    /// The discriminator stays in the tree as the detector a profile can still select.
    /// </remarks>
    private static readonly ModemProfile Hf300 = new(
        ModemMode.Hf300,
        BaudRate.From(300),
        Hertz.From(1600.0),
        Hertz.From(1800.0),
        Hertz.Zero,
        scrambled: false,
        DetectorKind.Correlator,
        SampleRate.FromDevice(8000));

    private static readonly ModemProfile G3Ruh9600 = new(
        ModemMode.G3Ruh_9600,
        BaudRate.From(9600),
        Hertz.Zero,
        Hertz.Zero,
        Hertz.From(4800.0),
        scrambled: true,
        DetectorKind.Discriminator,
        SampleRate.CdAudio);

    /// <summary>Returns the canonical profile for a mode.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The mode has no catalog row.</exception>
    public static ModemProfile For(ModemMode mode) => mode switch
    {
        ModemMode.Bell202_1200 => Bell2021200,
        ModemMode.Hf300 => Hf300,
        ModemMode.G3Ruh_9600 => G3Ruh9600,
        _ => throw new ArgumentOutOfRangeException(
            nameof(mode), mode, "No profile is defined for this mode."),
    };
}
