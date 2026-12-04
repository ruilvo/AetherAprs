// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems.G3ruh;

/// <summary>
/// G3RUH baseband modulator (ADR-0018): turns the serialized, scrambled bit stream into the
/// shaped bipolar baseband waveform a radio's FM stage converts to ±4.8 kHz deviation.
/// </summary>
/// <remarks>
/// <para>
/// G3RUH is not AFSK. At 9600 baud there is no tone pair: one symbol polarity is one level,
/// after NRZI so a 0 flips the level and a 1 holds it. The phone emits a zero-centred, full
/// scale baseband signal and the radio's modulator maps that level to a frequency excursion;
/// the profile's <see cref="ModemProfile.Deviation"/> is that excursion, a property of the
/// radio rather than of the audio. A real-valued sinusoid could not carry a signed
/// instantaneous frequency — a real signal's analytic frequency is non-negative — which is
/// exactly why the mode is baseband and the deviation is declared, not measured.
/// </para>
/// <para>
/// The scrambler runs first (ADR-0018), and NRZI after it, so a 0 becomes a level change and
/// a 1 a level hold. The level the shaper is driven with is then <c>+amplitude</c> or
/// <c>−amplitude</c> per symbol.
/// </para>
/// <para>
/// Pulse shaping matters here: a square-wave 9600-baud signal through a 48 kHz path is not the
/// spectrum the mode specifies, and its edges splatter energy the receiver's matched filter
/// must then reject. The shaper is a raised-cosine (Hann) transition of half a symbol at each
/// symbol edge, which band-limits the edges without the intersymbol interference a full
/// raised-cosine pulse would introduce at the slicer.
/// </para>
/// </remarks>
public sealed class BasebandFskModulator
{
    /// <summary>
    /// The fraction of a symbol each raised-cosine edge spends transitioning between the
    /// previous and next level. A quarter symbol keeps the transition inside the early part
    /// of the symbol so the eye is fully open at the symbol centre, where the slicer samples
    /// it, rather than the edge smearing the centre.
    /// </summary>
    private const double EdgeFraction = 0.25;

    private readonly ModemProfile _profile;

    /// <summary>
    /// Initializes a new instance of <see cref="BasebandFskModulator"/>.
    /// </summary>
    /// <param name="profile">The mode profile supplying the symbol rate.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="profile"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The profile is AFSK (a tone pair), not the baseband mode this modulator produces.
    /// </exception>
    public BasebandFskModulator(ModemProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (profile.MarkFrequency.Value != 0.0 || profile.SpaceFrequency.Value != 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile),
                profile,
                "The baseband modulator produces a baseband mode, not an AFSK tone pair.");
        }

        _profile = profile;
    }

    /// <summary>
    /// Modulates a serialized bit stream into the shaped baseband waveform.
    /// </summary>
    /// <param name="bits">The serialized bit stream (each element 0 or 1).</param>
    /// <param name="sampleRate">The output sample rate.</param>
    /// <param name="amplitude">Peak amplitude in the range (0, 1].</param>
    /// <returns>Mono baseband samples in the range [-amplitude, amplitude].</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="amplitude"/> is outside (0, 1].
    /// </exception>
    public float[] Modulate(ReadOnlySpan<byte> bits, SampleRate sampleRate, double amplitude = 0.9)
    {
        if (amplitude is <= 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(amplitude), amplitude, "Amplitude must be in (0, 1].");
        }

        if (bits.IsEmpty)
        {
            return [];
        }

        // Scramble first, then NRZI (ADR-0018): the scrambler whitens the payload so a run of
        // identical bits becomes transition-rich, and the descrambler on receive expects the
        // stream that was emitted here. Reversing the order is the classic mistake and the
        // loopback acceptance test catches it.
        G3RuhScrambler scrambler = new();

        // NRZI: a 0 flips the level, a 1 holds it, starting from +1 as the modulator and
        // the receiver both assume. The result is one ±1 level per bit.
        double[] levels = new double[bits.Length];
        double mark = 1.0;
        for (int index = 0; index < bits.Length; index++)
        {
            byte scrambled = scrambler.Scramble(bits[index]);
            if (scrambled == 0)
            {
                mark = -mark;
            }

            levels[index] = mark;
        }

        return ShapeLevels(levels, sampleRate, amplitude);
    }

    /// <summary>
    /// Shapes a sequence of ±1 symbol levels into a band-limited waveform. Exposed to the
    /// test assembly so a test can drive the shaper with a constant level and read back the
    /// exact decision level, rather than inferring it from a data-dependent NRZI pattern.
    /// </summary>
    /// <param name="levels">One ±1 level per symbol.</param>
    /// <param name="sampleRate">The output sample rate.</param>
    /// <param name="amplitude">Peak amplitude in the range (0, 1].</param>
    /// <returns>Mono baseband samples in the range [-amplitude, amplitude].</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the amplitude is out of range.</exception>
    internal float[] ShapeLevels(ReadOnlySpan<double> levels, SampleRate sampleRate, double amplitude)
    {
        if (amplitude is <= 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(amplitude), amplitude, "Amplitude must be in (0, 1].");
        }

        if (levels.IsEmpty)
        {
            return [];
        }

        double samplesPerBit = (double)sampleRate.Value / _profile.Baud.Value;
        int edgeSamples = Math.Max(1, (int)Math.Round(samplesPerBit * EdgeFraction));
        int totalSamples = (int)Math.Ceiling(levels.Length * samplesPerBit);
        float[] samples = new float[totalSamples];

        for (int index = 0; index < totalSamples; index++)
        {
            double position = index / samplesPerBit;
            int symbol = Math.Min((int)position, levels.Length - 1);
            double within = (position - symbol) * samplesPerBit;
            double current = levels[symbol];

            // The first edgeSamples of a symbol transition from the previous level to this
            // one along a raised cosine; the rest of the symbol holds the level.
            double level = current;
            if (symbol > 0 && within < edgeSamples)
            {
                double previous = levels[symbol - 1];
                double weight = RaisedCosine(within / edgeSamples);
                level = previous + ((current - previous) * weight);
            }

            samples[index] = (float)(amplitude * level);
        }

        return samples;
    }

    /// <summary>
    /// The raised-cosine (Hann) weighting of a position across a symbol edge, in [0, 1]: 0
    /// leaves the previous level untouched, 1 arrives at the next, and the curve is smooth at
    /// both ends so the shaped edge has no corner.
    /// </summary>
    private static double RaisedCosine(double fraction) =>
        0.5 * (1.0 - Math.Cos(Math.PI * fraction));
}
