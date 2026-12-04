// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

using NWaves.Filters.Base;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// Measures how much of the signal's energy the mark and the space tone each explain,
/// one sample at a time (ADR-0003).
///
/// Each tone gets a quadrature pair of Hann-windowed kernels, so the correlator reports
/// two powers and the decision metric is their magnitude ratio
/// <c>(|mark|² − |space|²) / (|mark|² + |space|²)</c>. The ratio is scale free, which is
/// what removes the need for an AGC in a radio whose audio gain is unknown, and it is a
/// soft value in [−1, 1] rather than a hard bit: the sign is the decision, the magnitude
/// is the margin.
///
/// The window spans two symbol periods, so a tone is integrated over twice the bit time
/// and the neighbouring band leaks in less. That costs about a bit of latency, which the
/// demodulator pays by delaying its bit boundaries instead of reading the eye early.
/// </summary>
public sealed class ToneCorrelator : IToneDetector
{
    /// <summary>How many symbol periods the integration window spans (ADR-0003).</summary>
    private const int CorrelationBits = 2;

    /// <summary>Keeps the ratio defined when a window holds no energy at all.</summary>
    private const double PowerFloor = 1e-12;

    private readonly FirFilter _energy;
    private readonly float[] _shape;
    private readonly float[] _history;
    private readonly double _markHertz;
    private readonly double _spaceHertz;
    private readonly int _sampleRateHertz;

    // The tone arms are rebuilt when the reference is shifted (ADR-0004).
    private FirFilter _markInPhase;
    private FirFilter _markQuadrature;
    private FirFilter _spaceInPhase;
    private FirFilter _spaceQuadrature;

    // The last window of input samples, so a rebuilt arm can be primed with the history it
    // would have seen and the shift costs no transient.
    private int _historyIndex;
    private int _historyCount;

    /// <summary>
    /// Initializes a new instance of <see cref="ToneCorrelator"/>.
    /// </summary>
    /// <param name="profile">The mode profile supplying the tone pair and symbol rate.</param>
    /// <param name="sampleRate">The rate the samples arrive at.</param>
    /// <exception cref="ArgumentNullException"><paramref name="profile"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The profile has no two-tone pair, so there is nothing to correlate against.
    /// </exception>
    public ToneCorrelator(ModemProfile profile, SampleRate sampleRate)
    {
        ArgumentNullException.ThrowIfNull(profile);

        double mark = profile.MarkFrequency.Value;
        double space = profile.SpaceFrequency.Value;
        if (mark <= 0.0 || space <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile),
                profile,
                "A tone correlator needs a profile with a mark and a space tone.");
        }

        double samplesPerBit = (double)sampleRate.Value / profile.Baud.Value;
        int window = Math.Max(8, (int)Math.Round(CorrelationBits * samplesPerBit));

        float[] shape = NormalisedHann(window);
        _shape = shape;
        _markHertz = mark;
        _spaceHertz = space;
        _sampleRateHertz = sampleRate.Value;
        _history = new float[window];

        _markInPhase = new FirFilter(Arm(shape, mark, sampleRate.Value, quadrature: false));
        _markQuadrature = new FirFilter(Arm(shape, mark, sampleRate.Value, quadrature: true));
        _spaceInPhase = new FirFilter(Arm(shape, space, sampleRate.Value, quadrature: false));
        _spaceQuadrature = new FirFilter(Arm(shape, space, sampleRate.Value, quadrature: true));

        float[] energyKernel = new float[window];
        for (int index = 0; index < window; index++)
        {
            energyKernel[index] = shape[index] * shape[index];
        }

        _energy = new FirFilter(energyKernel);

        WindowSamples = window;
        GroupDelaySamples = (window - 1) / 2.0;

        // The window spans two symbols and reads half a symbol late, which the demodulator
        // already compensated for; the eye centre it names is that same half symbol.
        EyeCentreSamples = 0.5 * samplesPerBit;
    }

    /// <summary>The integration window, in samples.</summary>
    public int WindowSamples { get; }

    /// <summary>
    /// The delay between a sample arriving and the centre of the window it belongs to,
    /// in samples. The timing loop subtracts it so a delayed transition does not read as
    /// a timing error.
    /// </summary>
    public double GroupDelaySamples { get; }

    /// <inheritdoc />
    public double EyeCentreSamples { get; }

    /// <summary>
    /// The phase of the mark arm's last correlation, in radians. Its advance from one
    /// symbol to the next is the carrier offset (ADR-0004).
    /// </summary>
    public double MarkPhase { get; private set; }

    /// <summary>The phase of the space arm's last correlation, in radians.</summary>
    public double SpacePhase { get; private set; }

    /// <summary>The shift the arms' reference frequencies are currently moved by.</summary>
    public FrequencyOffset AppliedOffset { get; private set; }

    /// <summary>
    /// Moves the reference frequencies of both arms by the same amount, which is what a
    /// receiver offset does to a tone pair: it translates them, it does not change their
    /// spacing (ADR-0004).
    /// </summary>
    /// <param name="offset">The shift to apply, relative to the profile's tone pair.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The shift would put a tone at or below zero hertz.
    /// </exception>
    public void ShiftBy(FrequencyOffset offset)
    {
        double mark = _markHertz + offset.Value;
        double space = _spaceHertz + offset.Value;
        if (mark <= 0.0 || space <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(offset),
                offset,
                "A reference shift must leave both tones above zero hertz.");
        }

        _markInPhase = Primed(new FirFilter(Arm(_shape, mark, _sampleRateHertz, quadrature: false)));
        _markQuadrature = Primed(new FirFilter(Arm(_shape, mark, _sampleRateHertz, quadrature: true)));
        _spaceInPhase = Primed(new FirFilter(Arm(_shape, space, _sampleRateHertz, quadrature: false)));
        _spaceQuadrature = Primed(new FirFilter(Arm(_shape, space, _sampleRateHertz, quadrature: true)));
        AppliedOffset = offset;
    }

    /// <summary>
    /// Consumes one sample and reports the tone measure it produced.
    /// </summary>
    /// <param name="sample">The next (already filtered) sample.</param>
    /// <returns>
    /// The soft value and its confidence. The soft value's sign is the tone — positive
    /// for mark — and its magnitude is the decision margin. The confidence is how much of
    /// the window's energy the decided tone explains: near one for a tone, near zero for
    /// noise, and independent of the channel's gain.
    /// </returns>
    public (float SoftValue, float Confidence) Correlate(float sample)
    {
        _history[_historyIndex] = sample;
        _historyIndex = _historyIndex + 1 == _history.Length ? 0 : _historyIndex + 1;
        if (_historyCount < _history.Length)
        {
            _historyCount++;
        }

        float markInPhase = _markInPhase.Process(sample);
        float markQuadrature = _markQuadrature.Process(sample);
        float spaceInPhase = _spaceInPhase.Process(sample);
        float spaceQuadrature = _spaceQuadrature.Process(sample);

        MarkPhase = Math.Atan2(markQuadrature, markInPhase);
        SpacePhase = Math.Atan2(spaceQuadrature, spaceInPhase);

        double markPower = (markInPhase * markInPhase) + (markQuadrature * markQuadrature);
        double spacePower = (spaceInPhase * spaceInPhase) + (spaceQuadrature * spaceQuadrature);
        double totalPower = markPower + spacePower;

        float softValue = (float)((markPower - spacePower) / (totalPower + PowerFloor));

        double windowEnergy = _energy.Process(sample * sample);
        double coherence = Math.Sqrt(Math.Max(markPower, spacePower))
            / Math.Sqrt((WindowSamples * windowEnergy) + PowerFloor);

        return (softValue, (float)Math.Clamp(coherence, 0.0, 1.0));
    }

    /// <inheritdoc />
    (float SoftValue, float Confidence) IToneDetector.Detect(float sample) => Correlate(sample);

    /// <summary>
    /// Clears the delay state of every kernel and returns the references to the profile's
    /// own tone pair, so a reused correlator starts where a fresh one does.
    /// </summary>
    public void Reset()
    {
        if (AppliedOffset.Value != 0.0)
        {
            _markInPhase = new FirFilter(Arm(_shape, _markHertz, _sampleRateHertz, quadrature: false));
            _markQuadrature = new FirFilter(Arm(_shape, _markHertz, _sampleRateHertz, quadrature: true));
            _spaceInPhase = new FirFilter(Arm(_shape, _spaceHertz, _sampleRateHertz, quadrature: false));
            _spaceQuadrature = new FirFilter(Arm(_shape, _spaceHertz, _sampleRateHertz, quadrature: true));
            AppliedOffset = FrequencyOffset.Zero;
        }

        _markInPhase.Reset();
        _markQuadrature.Reset();
        _spaceInPhase.Reset();
        _spaceQuadrature.Reset();
        _energy.Reset();
        Array.Clear(_history);
        _historyIndex = 0;
        _historyCount = 0;
        MarkPhase = 0.0;
        SpacePhase = 0.0;
    }

    /// <summary>
    /// Replays the window of input the correlator has already seen into a freshly built
    /// arm, so the arm starts in the state the running one was in and the reference shift
    /// loses no samples.
    /// </summary>
    private FirFilter Primed(FirFilter filter)
    {
        for (int count = 0; count < _historyCount; count++)
        {
            int index = _historyIndex - _historyCount + count;
            if (index < 0)
            {
                index += _history.Length;
            }

            filter.Process(_history[index]);
        }

        return filter;
    }

    /// <summary>
    /// A unit-energy Hann window: the taper that trades the rectangular window's spectral
    /// leakage for a wider main lobe, and the shape the confidence normalisation assumes.
    /// </summary>
    private static float[] NormalisedHann(int length)
    {
        float[] shape = new float[length];
        double energy = 0.0;
        for (int index = 0; index < length; index++)
        {
            double value = 0.5 - (0.5 * Math.Cos(2.0 * Math.PI * index / (length - 1)));
            shape[index] = (float)value;
            energy += value * value;
        }

        float scale = (float)(1.0 / Math.Sqrt(energy));
        for (int index = 0; index < length; index++)
        {
            shape[index] *= scale;
        }

        return shape;
    }

    /// <summary>One quadrature arm of a tone's matched filter.</summary>
    private static float[] Arm(float[] shape, double frequency, int sampleRate, bool quadrature)
    {
        float[] kernel = new float[shape.Length];
        for (int index = 0; index < shape.Length; index++)
        {
            double phase = 2.0 * Math.PI * frequency * index / sampleRate;
            kernel[index] = shape[index] * (float)(quadrature ? Math.Sin(phase) : Math.Cos(phase));
        }

        return kernel;
    }
}
