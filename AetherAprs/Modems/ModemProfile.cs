// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems;

/// <summary>
/// The modulation parameters of one mode (ADR-0007). A profile is produced by
/// <see cref="ModemProfiles"/> from its <see cref="ModemMode"/>; the constructor is
/// internal so a caller cannot assemble a profile the catalog would not.
/// </summary>
public sealed record ModemProfile
{
    internal ModemProfile(
        ModemMode mode,
        BaudRate baud,
        Hertz markFrequency,
        Hertz spaceFrequency,
        Hertz deviation,
        bool scrambled,
        DetectorKind detector,
        SampleRate minimumSampleRate,
        Hertz? tuneOffset = null)
    {
        Mode = mode;
        Baud = baud;
        MarkFrequency = markFrequency;
        SpaceFrequency = spaceFrequency;
        Deviation = deviation;
        Scrambled = scrambled;
        Detector = detector;
        MinimumSampleRate = minimumSampleRate;
        TuneOffset = tuneOffset ?? Hertz.Zero;
    }

    /// <summary>The mode this profile describes.</summary>
    public ModemMode Mode { get; }

    /// <summary>The symbol rate.</summary>
    public BaudRate Baud { get; }

    /// <summary>The mark tone of an AFSK profile; <see cref="Hertz.Zero"/> for baseband FSK.</summary>
    public Hertz MarkFrequency { get; }

    /// <summary>The space tone of an AFSK profile; <see cref="Hertz.Zero"/> for baseband FSK.</summary>
    public Hertz SpaceFrequency { get; }

    /// <summary>
    /// The offset from the channel centre of a baseband FSK profile;
    /// <see cref="Hertz.Zero"/> for AFSK, whose shift lives in the tone pair.
    /// </summary>
    public Hertz Deviation { get; }

    /// <summary>Whether the bit stream is scrambled before NRZI (G3RUH, ADR-0018).</summary>
    public bool Scrambled { get; }

    /// <summary>The detector that recovers symbols from the signal.</summary>
    public DetectorKind Detector { get; }

    /// <summary>
    /// The lowest sample rate at which this mode produces symbols (ADR-0017). A
    /// device below the floor is refused rather than left to produce garbage.
    /// </summary>
    public SampleRate MinimumSampleRate { get; }

    /// <summary>The per-port tuning offset; the catalog row is <see cref="Hertz.Zero"/>.</summary>
    public Hertz TuneOffset { get; }

    /// <summary>
    /// Returns a copy of this profile with both tones moved by <paramref name="tuneOffset"/>,
    /// which is what the operator's manual tuning shift does (ADR-0004, ADR-0015). The
    /// pair is translated, not re-spaced, so the shift and the modulation index are
    /// unchanged. Because the modulator and the demodulator both read the tone pair from
    /// this profile, one value shifts receive and transmit alike.
    /// </summary>
    /// <param name="tuneOffset">The shift to apply to both tones, in hertz.</param>
    /// <returns>The shifted profile.</returns>
    public ModemProfile WithTuneOffset(Hertz tuneOffset) => new(
        Mode,
        Baud,
        Hertz.From(MarkFrequency.Value + tuneOffset.Value),
        Hertz.From(SpaceFrequency.Value + tuneOffset.Value),
        Deviation,
        Scrambled,
        Detector,
        MinimumSampleRate,
        tuneOffset);
}
