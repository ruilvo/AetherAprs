// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// Frequency-discriminator detector for narrow-shift AFSK (ADR-0015): down-converts the
/// filtered signal to baseband around the profile's centre frequency, measures the
/// instantaneous frequency from the phase difference of successive samples, integrates it
/// over part of a symbol, and slices at zero hertz.
/// </summary>
/// <remarks>
/// <para>
/// At HF 300 baud the modulation index is <c>h = shift / baud ≈ 0.67</c>. A one-bit tone
/// pair is not orthogonal there, so a per-bit correlator has almost no decision margin;
/// detecting how fast the phase advances separates the tones instead, and it is independent
/// of amplitude, which is what makes a fading channel survivable without an AGC.
/// </para>
/// <para>
/// The real input is mixed down with a quadrature local oscillator at the profile's centre
/// frequency and low-passed, which leaves the mark at a negative baseband frequency and
/// the space at a positive one. The instantaneous baseband frequency is the argument of
/// <c>z[n] · conj(z[n−1])</c>. The soft value is its circular mean over roughly half a
/// symbol: long enough to reject the noise above the bit rate, short enough not to smear
/// the adjacent bit.
/// </para>
/// <para>
/// The confidence is the steadiness of that instantaneous frequency across the window, not
/// its phasor coherence. A single tone advances at a constant rate; band-limited noise
/// rotates at a rate that jumps sample to sample, and its coherence stays high while its
/// frequency is all over the place. Measuring the spread is what lets the decoder tell a
/// marginal tone from a noise burst of the same amplitude.
/// </para>
/// <para>
/// The decision is read where the symbol timing loop says the eye is widest. The half
/// symbol is what the demodulator already compensates for; the mixer's low-pass and the
/// integration's own read-late are what the timing loop is told about through
/// <see cref="GroupDelaySamples"/>. The reported phase advances at the absolute signal
/// frequency, so the carrier offset estimator (ADR-0004) reads the same rotation it reads
/// from the correlator, and <see cref="ShiftBy"/> moves the oscillator so the residual is
/// measured after the operator's tuning correction.
/// </para>
/// </remarks>
public sealed class DiscriminatorDetector : IToneDetector
{
    /// <summary>How many symbol periods the instantaneous-frequency average spans.</summary>
    private const double IntegrationBits = 0.5;

    /// <summary>
    /// The low-pass on the two mixer arms, as a multiple of the half shift. Wide enough to
    /// pass both tones, narrow enough to reject the mixer's image an octave and more away.
    /// </summary>
    private const double MixerCutoffShifts = 3.0;

    /// <summary>
    /// How many cascaded one-poles the mixer's low-pass holds. Two sections put the image
    /// some 36 dB down instead of 18, which is what keeps the instantaneous frequency from
    /// chattering across zero during a tone change and confusing the timing loop.
    /// </summary>
    private const int MixerPoles = 2;

    /// <summary>One full turn, the phase the accumulator reports modulo.</summary>
    private const double TwoPi = 2.0 * Math.PI;

    private readonly double _sampleRate;
    private readonly double _centreHertz;
    private readonly double _halfShiftHertz;
    private readonly double _halfShiftRadians;
    private readonly double _mixerAlpha;
    private readonly int _window;
    private readonly double[] _stepRecent;
    private readonly double[] _phasorReal;
    private readonly double[] _phasorImaginary;

    // The quadrature local oscillator the signal is mixed down by; a pure tone at the
    // centre frequency lands on zero hertz. Shifting the reference moves the oscillator.
    private double _oscillatorPhase;
    private double _oscillatorIncrement;

    // The cascaded one-pole low-pass state of the two mixer arms.
    private readonly double[] _mixerReal;
    private readonly double[] _mixerImaginary;

    // The previous complex baseband sample, so the phase can be differenced.
    private double _previousReal;
    private double _previousImaginary;
    private bool _hasPrevious;

    // The window of instantaneous phase steps (the frequency estimate), its mean and its
    // mean square, so the spread is a running statistic.
    private int _stepIndex;
    private int _stepCount;
    private double _stepSum;
    private double _stepSquareSum;

    // The window of unit phasors, whose argument is the mean frequency and whose resultant
    // length measures how much the phase advanced coherently.
    private double _phasorRealSum;
    private double _phasorImaginarySum;

    // The accumulated absolute phase, so the offset estimator sees the signal's own
    // rotation rather than the baseband's.
    private double _analyticPhase;

    private float _softValue;

    /// <summary>
    /// Initializes a new instance of <see cref="DiscriminatorDetector"/>.
    /// </summary>
    /// <param name="profile">The mode profile supplying the tone pair and symbol rate.</param>
    /// <param name="sampleRate">The rate the samples arrive at.</param>
    /// <exception cref="ArgumentNullException"><paramref name="profile"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The profile has no two-tone pair, so there is no centre to down-convert around.
    /// </exception>
    public DiscriminatorDetector(ModemProfile profile, SampleRate sampleRate)
    {
        ArgumentNullException.ThrowIfNull(profile);

        double mark = profile.MarkFrequency.Value;
        double space = profile.SpaceFrequency.Value;
        if (mark <= 0.0 || space <= 0.0 || Math.Abs(space - mark) < 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile),
                profile,
                "A frequency discriminator needs a profile with two distinct tones.");
        }

        double samplesPerBit = (double)sampleRate.Value / profile.Baud.Value;
        _window = Math.Max(4, (int)Math.Round(IntegrationBits * samplesPerBit));

        _sampleRate = sampleRate.Value;
        _centreHertz = 0.5 * (mark + space);
        _halfShiftHertz = 0.5 * (space - mark);
        _halfShiftRadians = TwoPi * _halfShiftHertz / _sampleRate;

        double mixerCutoff = MixerCutoffShifts * _halfShiftHertz;
        _mixerAlpha = 1.0 - Math.Exp(-TwoPi * mixerCutoff / _sampleRate);
        _mixerReal = new double[MixerPoles];
        _mixerImaginary = new double[MixerPoles];

        _stepRecent = new double[_window];
        _phasorReal = new double[_window];
        _phasorImaginary = new double[_window];

        SetReference(_centreHertz);

        // The eye centre the demodulator reads at is half a symbol past the bit boundary;
        // the demodulator adds the pre-filter's delay. The detector's own lag is reported to
        // the timing loop through the group delay, which is where a sample's soft value sits
        // relative to the signal it describes.
        double mixerDelay = MixerPoles * ((_mixerAlpha > 0.0 ? 1.0 / _mixerAlpha : 0.0) - 1.0);
        GroupDelaySamples = ((_window - 1) / 2.0) + mixerDelay;
        EyeCentreSamples = 0.5 * samplesPerBit;
        WindowSamples = _window;
    }

    /// <inheritdoc />
    public int WindowSamples { get; }

    /// <inheritdoc />
    public double GroupDelaySamples { get; }

    /// <inheritdoc />
    public double EyeCentreSamples { get; }

    /// <inheritdoc />
    public double MarkPhase => Wrap(_analyticPhase);

    /// <inheritdoc />
    public double SpacePhase => Wrap(_analyticPhase);

    /// <inheritdoc />
    public void ShiftBy(FrequencyOffset offset)
    {
        SetReference(_centreHertz + offset.Value);
    }

    /// <inheritdoc />
    public (float SoftValue, float Confidence) Detect(float sample)
    {
        _oscillatorPhase += _oscillatorIncrement;
        double cosine = Math.Cos(_oscillatorPhase);
        double sine = Math.Sin(_oscillatorPhase);

        // Cascaded one-pole low-passes on each mixer arm, which keep the wanted baseband
        // component and reject the mixer's image a whole tone pair away.
        double mixedReal = sample * cosine;
        double mixedImaginary = -sample * sine;
        for (int pole = 0; pole < MixerPoles; pole++)
        {
            _mixerReal[pole] += _mixerAlpha * (mixedReal - _mixerReal[pole]);
            _mixerImaginary[pole] += _mixerAlpha * (mixedImaginary - _mixerImaginary[pole]);
            mixedReal = _mixerReal[pole];
            mixedImaginary = _mixerImaginary[pole];
        }

        double basebandReal = _mixerReal[MixerPoles - 1];
        double basebandImaginary = _mixerImaginary[MixerPoles - 1];

        if (!_hasPrevious)
        {
            _previousReal = basebandReal;
            _previousImaginary = basebandImaginary;
            _hasPrevious = true;
            return (_softValue, 0f);
        }

        // z[n] · conj(z[n−1]): its argument is the phase advanced in one sample.
        double productReal = (basebandReal * _previousReal) + (basebandImaginary * _previousImaginary);
        double productImaginary = (basebandImaginary * _previousReal) - (basebandReal * _previousImaginary);
        _previousReal = basebandReal;
        _previousImaginary = basebandImaginary;

        double stepPhase = Math.Atan2(productImaginary, productReal);
        Accumulate(stepPhase);

        double averagePhase = Math.Atan2(_phasorImaginarySum, _phasorRealSum);
        double averageHertz = averagePhase * _sampleRate / TwoPi;

        // Mark sits below the centre frequency, so a negative baseband frequency is mark.
        _softValue = (float)Math.Clamp(-averageHertz / _halfShiftHertz, -1.0, 1.0);

        // The absolute phase is the signal's own: the baseband phase the mixer measured
        // plus the oscillator's advance at the centre frequency.
        _analyticPhase += stepPhase + _oscillatorIncrement;

        return (_softValue, Confidence());
    }

    /// <inheritdoc />
    public void Reset()
    {
        _oscillatorPhase = 0.0;
        SetReference(_centreHertz);
        Array.Clear(_mixerReal);
        Array.Clear(_mixerImaginary);
        _previousReal = 0.0;
        _previousImaginary = 0.0;
        _hasPrevious = false;
        Array.Clear(_stepRecent);
        Array.Clear(_phasorReal);
        Array.Clear(_phasorImaginary);
        _stepIndex = 0;
        _stepCount = 0;
        _stepSum = 0.0;
        _stepSquareSum = 0.0;
        _phasorRealSum = 0.0;
        _phasorImaginarySum = 0.0;
        _analyticPhase = 0.0;
        _softValue = 0f;
    }

    /// <summary>
    /// How much the window looks like one of the two tones: how close the mean frequency is
    /// to a tone, and how steadily it held there. A single tone is close and steady (near
    /// one); band-limited noise sits near the centre with a jittering frequency (near zero);
    /// a window straddling a tone change is near the centre too (near zero).
    /// </summary>
    private float Confidence()
    {
        if (_stepCount < 2)
        {
            return 0f;
        }

        double mean = _stepSum / _stepCount;
        double variance = Math.Max(0.0, (_stepSquareSum / _stepCount) - (mean * mean));
        double spread = Math.Sqrt(variance) / _halfShiftRadians;
        double closeness = Math.Abs(mean) / _halfShiftRadians;

        return (float)Math.Clamp(closeness * (1.0 - spread), 0.0, 1.0);
    }

    /// <summary>
    /// Points the local oscillator at <paramref name="referenceHertz"/>. The phase itself is
    /// left where it was, so a reference shift is a change of rate and not a click.
    /// </summary>
    private void SetReference(double referenceHertz)
    {
        if (referenceHertz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(referenceHertz),
                referenceHertz,
                "A reference frequency must stay above zero hertz.");
        }

        _oscillatorIncrement = TwoPi * referenceHertz / _sampleRate;
    }

    private void Accumulate(double stepPhase)
    {
        double oldStep = _stepRecent[_stepIndex];
        double oldReal = _phasorReal[_stepIndex];
        double oldImaginary = _phasorImaginary[_stepIndex];

        _stepSum = _stepSum - oldStep + stepPhase;
        _stepSquareSum = _stepSquareSum - (oldStep * oldStep) + (stepPhase * stepPhase);
        _phasorRealSum = _phasorRealSum - oldReal + Math.Cos(stepPhase);
        _phasorImaginarySum = _phasorImaginarySum - oldImaginary + Math.Sin(stepPhase);

        _stepRecent[_stepIndex] = stepPhase;
        _phasorReal[_stepIndex] = Math.Cos(stepPhase);
        _phasorImaginary[_stepIndex] = Math.Sin(stepPhase);

        _stepIndex = _stepIndex + 1 == _window ? 0 : _stepIndex + 1;
        if (_stepCount < _window)
        {
            _stepCount++;
        }
    }

    /// <summary>Maps a phase onto the half-open turn around zero.</summary>
    private static double Wrap(double radians)
    {
        double wrapped = radians % TwoPi;
        if (wrapped > Math.PI)
        {
            wrapped -= TwoPi;
        }
        else if (wrapped <= -Math.PI)
        {
            wrapped += TwoPi;
        }

        return wrapped;
    }
}
