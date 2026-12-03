// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// Band-pass pre-filter ahead of the AFSK tone correlator (ADR-0003): a cascade of two
/// second-order sections whose pass band is derived from the mode profile's tone pair.
///
/// The filter is the reason a real receiver can decode at the SNR a radio link actually
/// offers. A correlator integrating unfiltered audio collects every adjacent station,
/// every squelch tail and the receiver's own noise floor; the pass band keeps the two
/// tones and their modulation sidebands and discards the rest.
///
/// Coefficients are <see cref="double"/>, evaluated once per profile and sample rate.
/// State is transposed direct form II, also <see cref="double"/>, so a long capture does
/// not accumulate float rounding in the recursions.
/// </summary>
public sealed class BandPassFilter
{
    /// <summary>How far outside the tone pair the pass band extends, as a fraction of the tone spacing.</summary>
    private const double GuardFraction = 0.17;

    /// <summary>How many second-order sections the cascade holds.</summary>
    private const int Sections = 2;

    /// <summary>
    /// A second-order section is 3 dB down at a normalised detuning of one; two cascaded
    /// sections are 3 dB down at √(√2 − 1) of that, so each section is widened by the same
    /// factor to keep the cascade's own −3 dB bandwidth equal to the profile's.
    /// </summary>
    private static readonly double SectionQFactor = Math.Sqrt(Math.Sqrt(2.0) - 1.0);

    private readonly Biquad[] _sections;

    /// <summary>
    /// Initializes a new instance of <see cref="BandPassFilter"/> for one mode profile.
    /// </summary>
    /// <param name="profile">The mode profile whose tone pair sets the pass band.</param>
    /// <param name="sampleRate">The rate the samples arrive at.</param>
    /// <exception cref="ArgumentNullException"><paramref name="profile"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The profile has no two-tone pair, so it has no pass band to place. A baseband profile
    /// uses a different front end (ADR-0018).
    /// </exception>
    public BandPassFilter(ModemProfile profile, SampleRate sampleRate)
    {
        ArgumentNullException.ThrowIfNull(profile);

        double mark = profile.MarkFrequency.Value;
        double space = profile.SpaceFrequency.Value;
        if (mark <= 0.0 || space <= 0.0 || Math.Abs(space - mark) < 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile),
                profile,
                "A band-pass filter needs a profile with two distinct tones.");
        }

        double low = Math.Min(mark, space);
        double high = Math.Max(mark, space);
        double guard = GuardFraction * (high - low);
        double lowerEdge = low - guard;
        double upperEdge = high + guard;

        CentreFrequencyHz = 0.5 * (lowerEdge + upperEdge);
        BandwidthHz = upperEdge - lowerEdge;

        double omega = 2.0 * Math.PI * CentreFrequencyHz / sampleRate.Value;
        double sectionQ = (CentreFrequencyHz / BandwidthHz) * SectionQFactor;
        double alpha = Math.Sin(omega) / (2.0 * sectionQ);
        double a0 = 1.0 + alpha;

        // RBJ constant-0-dB-peak-gain band-pass, normalised so a0 is one.
        double b0 = alpha / a0;
        double b1 = 0.0;
        double b2 = -alpha / a0;
        double a1 = -2.0 * Math.Cos(omega) / a0;
        double a2 = (1.0 - alpha) / a0;

        PoleRadius = Math.Sqrt(a2);
        GroupDelaySamples = Sections * GroupDelayAt(b0, b1, b2, a1, a2, omega);

        _sections = new Biquad[Sections];
        for (int index = 0; index < Sections; index++)
        {
            _sections[index] = new Biquad(b0, b1, b2, a1, a2);
        }
    }

    /// <summary>The centre of the pass band, in hertz.</summary>
    public double CentreFrequencyHz { get; }

    /// <summary>The width of the pass band between its −3 dB edges, in hertz.</summary>
    public double BandwidthHz { get; }

    /// <summary>
    /// The radius of the pole pair furthest from the origin. A stable section keeps its
    /// poles strictly inside the unit circle (ADR-0003).
    /// </summary>
    public double PoleRadius { get; }

    /// <summary>
    /// The group delay of the cascade at the centre frequency, in samples. The demodulator
    /// subtracts this from the tone envelope so a delayed transition is not read as a
    /// timing error.
    /// </summary>
    public double GroupDelaySamples { get; }

    /// <summary>
    /// Filters a block of samples in place-order, writing one output per input.
    /// </summary>
    /// <param name="input">The samples to filter.</param>
    /// <param name="output">Where the filtered samples are written; must hold an output per input.</param>
    /// <exception cref="ArgumentException"><paramref name="output"/> is shorter than <paramref name="input"/>.</exception>
    public void Process(ReadOnlySpan<float> input, Span<float> output)
    {
        if (output.Length < input.Length)
        {
            throw new ArgumentException("The output block must hold one sample per input.", nameof(output));
        }

        for (int index = 0; index < input.Length; index++)
        {
            output[index] = Process(input[index]);
        }
    }

    /// <summary>Filters one sample.</summary>
    /// <param name="sample">The sample to filter.</param>
    /// <returns>The filtered sample.</returns>
    public float Process(float sample)
    {
        float value = sample;
        for (int index = 0; index < _sections.Length; index++)
        {
            value = _sections[index].Process(value);
        }

        return value;
    }

    /// <summary>Clears the delay state of every section.</summary>
    public void Reset()
    {
        for (int index = 0; index < _sections.Length; index++)
        {
            _sections[index].Reset();
        }
    }

    /// <summary>
    /// The group delay of one second-order section at <paramref name="omega"/>, in samples,
    /// from the numerical derivative of its phase response.
    /// </summary>
    private static double GroupDelayAt(double b0, double b1, double b2, double a1, double a2, double omega)
    {
        const double Step = 1e-5;
        double above = PhaseAt(b0, b1, b2, a1, a2, omega + Step);
        double below = PhaseAt(b0, b1, b2, a1, a2, omega - Step);
        return -Wrap(above - below) / (2.0 * Step);
    }

    private static double PhaseAt(double b0, double b1, double b2, double a1, double a2, double omega)
    {
        double cosine = Math.Cos(omega);
        double sine = Math.Sin(omega);
        double cosineDouble = Math.Cos(2.0 * omega);
        double sineDouble = Math.Sin(2.0 * omega);

        double numeratorReal = b0 + (b1 * cosine) + (b2 * cosineDouble);
        double numeratorImaginary = -((b1 * sine) + (b2 * sineDouble));
        double denominatorReal = 1.0 + (a1 * cosine) + (a2 * cosineDouble);
        double denominatorImaginary = -((a1 * sine) + (a2 * sineDouble));

        return Math.Atan2(numeratorImaginary, numeratorReal)
            - Math.Atan2(denominatorImaginary, denominatorReal);
    }

    private static double Wrap(double phase)
    {
        while (phase > Math.PI)
        {
            phase -= 2.0 * Math.PI;
        }

        while (phase < -Math.PI)
        {
            phase += 2.0 * Math.PI;
        }

        return phase;
    }

    /// <summary>One second-order section in transposed direct form II.</summary>
    private struct Biquad
    {
        private readonly double _b1;
        private readonly double _b2;
        private readonly double _a1;
        private readonly double _a2;
        private readonly double _b0;
        private double _state1;
        private double _state2;

        public Biquad(double b0, double b1, double b2, double a1, double a2)
        {
            _b0 = b0;
            _b1 = b1;
            _b2 = b2;
            _a1 = a1;
            _a2 = a2;
            _state1 = 0.0;
            _state2 = 0.0;
        }

        public float Process(float input)
        {
            double sample = input;
            double output = (_b0 * sample) + _state1;
            _state1 = (_b1 * sample) - (_a1 * output) + _state2;
            _state2 = (_b2 * sample) - (_a2 * output);
            return (float)output;
        }

        public void Reset()
        {
            _state1 = 0.0;
            _state2 = 0.0;
        }
    }
}
