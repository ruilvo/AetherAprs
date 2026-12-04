// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// Second-order digital phase-locked loop that recovers the symbol clock from the
/// tone transitions of an AFSK signal (ADR-0002).
///
/// The loop keeps a phase in bits where 0 is a bit boundary and 0.5 is the eye
/// centre, advances it by <c>1 / BitPeriodEstimate</c> per sample, and nudges it
/// towards each observed tone transition. The proportional term removes the
/// instantaneous phase error and the integral term tracks a fractional bit period,
/// so a transmitter and receiver clock that differ by a fraction of a percent are
/// followed instead of accumulating drift across the frame.
/// </summary>
/// <remarks>
/// A transition is the zero crossing of the demodulator's soft tone value: NRZI
/// encodes a 0 as a change of tone, and HDLC bit-stuffing bounds a run of 1s to five
/// bits, so transitions are frequent enough to keep the loop fed.
///
/// The loop starts on the nominal grid, unlocked: the first transition measures the
/// offset between the capture and the sender's clock and the proportional term pulls
/// the phase onto it, which is why a preamble flag acquires the loop before the frame
/// payload arrives.
///
/// <see cref="Locked"/> is declared only after eight consecutive transitions land
/// within <see cref="LockThreshold"/> bits of the predicted boundary. Noise produces
/// transitions too, but their errors are spread over the whole ±0.5 bit window, so
/// the window of eight is not reached by accident.
/// </remarks>
public sealed class SymbolTimingLoop
{
    /// <summary>Proportional gain: the fraction of the phase error removed per transition.</summary>
    private const double PhaseGain = 0.25;

    /// <summary>Integral gain: the fraction of the bit period corrected per bit of error.</summary>
    private const double PeriodGain = 0.02;

    /// <summary>
    /// The bit period, in samples, at which <see cref="PeriodGain"/> is the intended time
    /// constant — the 1200-baud Bell 202 grid. The integral term nudges the period by
    /// <c>gain · error · period</c> per transition, so a mode whose bit is many samples long
    /// (HF's 160-sample bit against Bell's 40) covers four times the period in the same
    /// fraction and random-walks off the bit. Scaling the gain by the period keeps the
    /// loop's time constant the same in bits, whatever the sample rate and baud rate.
    /// </summary>
    private const double ReferenceBitPeriodSamples = 40.0;

    /// <summary>How many consecutive tight transitions prove the loop is locked.</summary>
    private const int LockTransitions = 8;

    /// <summary>The phase error, in bits, that counts as a tight transition.</summary>
    private const double LockThreshold = 0.1;

    /// <summary>How far the period estimate may wander from nominal, as a fraction.</summary>
    private const double PullInRange = 0.05;

    private readonly double _nominalBitPeriod;
    private readonly double _softValueDelayBits;
    private readonly double _periodGain;

    private double _bitPeriod;
    private double _phase;
    private bool _hasPrevious;
    private float _previousSoft;
    private int _consecutiveLockedTransitions;

    /// <summary>
    /// Initializes a new instance of <see cref="SymbolTimingLoop"/>.
    /// </summary>
    /// <param name="nominalBitPeriodSamples">
    /// The expected number of samples per bit, from the sample rate and symbol rate.
    /// </param>
    /// <param name="softValueDelaySamples">
    /// The group delay of the tone detector that produces the soft value, in samples.
    /// The loop subtracts it so a delayed crossing is not mistaken for a timing error.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The period is not finite or is shorter than two samples.
    /// </exception>
    public SymbolTimingLoop(double nominalBitPeriodSamples, double softValueDelaySamples = 0.0)
        : this(nominalBitPeriodSamples, softValueDelaySamples, integralGain: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="SymbolTimingLoop"/> with an explicit integral
    /// gain, so a mode with a shaped baseband pulse whose edges produce spurious zero crossings
    /// can suppress the period term and track the phase alone. A null integral gain keeps the
    /// default, proportional-to-bit-period behaviour the AFSK modes rely on.
    /// </summary>
    /// <param name="nominalBitPeriodSamples">
    /// The expected number of samples per bit, from the sample rate and symbol rate.
    /// </param>
    /// <param name="softValueDelaySamples">
    /// The group delay of the tone detector that produces the soft value, in samples.
    /// </param>
    /// <param name="integralGain">
    /// The fraction of the bit period corrected per bit of error, or null for the default. Zero
    /// disables the period term, leaving a phase-only loop.
    /// </param>
    public SymbolTimingLoop(
        double nominalBitPeriodSamples,
        double softValueDelaySamples,
        double? integralGain)
    {
        if (!double.IsFinite(nominalBitPeriodSamples) || nominalBitPeriodSamples < 2.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nominalBitPeriodSamples),
                nominalBitPeriodSamples,
                "A bit period must be a finite number of at least two samples.");
        }

        if (!double.IsFinite(softValueDelaySamples))
        {
            throw new ArgumentOutOfRangeException(
                nameof(softValueDelaySamples),
                softValueDelaySamples,
                "A detector delay must be finite.");
        }

        if (integralGain is { } gain && !double.IsFinite(gain))
        {
            throw new ArgumentOutOfRangeException(
                nameof(integralGain),
                gain,
                "An integral gain must be finite.");
        }

        _nominalBitPeriod = nominalBitPeriodSamples;
        _bitPeriod = nominalBitPeriodSamples;
        _softValueDelayBits = softValueDelaySamples / nominalBitPeriodSamples;
        _periodGain = integralGain
            ?? (PeriodGain * Math.Min(1.0, ReferenceBitPeriodSamples / nominalBitPeriodSamples));
    }

    /// <summary>
    /// Initializes a new instance of <see cref="SymbolTimingLoop"/>.
    /// </summary>
    /// <param name="nominalBitPeriodSamples">
    /// The expected number of samples per bit, from the sample rate and symbol rate.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The period is not finite or is shorter than two samples.
    /// </exception>
    public SymbolTimingLoop(double nominalBitPeriodSamples)
    {
        if (!double.IsFinite(nominalBitPeriodSamples) || nominalBitPeriodSamples < 2.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nominalBitPeriodSamples),
                nominalBitPeriodSamples,
                "A bit period must be a finite number of at least two samples.");
        }

        _nominalBitPeriod = nominalBitPeriodSamples;
        _bitPeriod = nominalBitPeriodSamples;
        _softValueDelayBits = 0.0;
        _periodGain = PeriodGain * Math.Min(1.0, ReferenceBitPeriodSamples / nominalBitPeriodSamples);
    }

    /// <summary>Whether the loop has tracked eight consecutive tight transitions.</summary>
    public bool Locked { get; private set; }

    /// <summary>The last phase error, in bits, in the range ±0.5.</summary>
    public double TimingError { get; private set; }

    /// <summary>The tracked bit period, in samples.</summary>
    public double BitPeriodEstimate => _bitPeriod;

    /// <summary>How many tone transitions the loop has observed since the last reset.</summary>
    public long TransitionsSeen { get; private set; }

    /// <summary>
    /// Advances the loop by one sample.
    /// </summary>
    /// <param name="softValue">
    /// The demodulator's tone measure for this sample; its sign is the current tone.
    /// </param>
    /// <returns><see langword="true"/> when this sample crossed a bit boundary.</returns>
    public bool Process(float softValue)
    {
        bool boundary = false;

        _phase += 1.0 / _bitPeriod;
        if (_phase >= 1.0)
        {
            _phase -= 1.0;
            boundary = true;
        }

        if (_hasPrevious && IsTransition(_previousSoft, softValue))
        {
            ProcessTransition(softValue);
        }

        _previousSoft = softValue;
        _hasPrevious = true;
        return boundary;
    }

    /// <summary>
    /// Returns the loop to its unlocked state, forgetting the phase reference, the
    /// tracked period and the lock window.
    /// </summary>
    public void Reset()
    {
        _bitPeriod = _nominalBitPeriod;
        _phase = 0.0;
        _hasPrevious = false;
        _previousSoft = 0f;
        _consecutiveLockedTransitions = 0;
        Locked = false;
        TimingError = 0.0;
        TransitionsSeen = 0;
    }

    private static bool IsTransition(float previous, float current) =>
        (previous >= 0f) != (current >= 0f);

    /// <summary>Applies one observed transition to the phase and period estimates.</summary>
    private void ProcessTransition(float softValue)
    {
        double step = 1.0 / _bitPeriod;
        double previousPhase = _phase - step;
        double previousMagnitude = Math.Abs(_previousSoft);
        double currentMagnitude = Math.Abs(softValue);
        double fraction = previousMagnitude + currentMagnitude <= double.Epsilon
            ? 0.5
            : previousMagnitude / (previousMagnitude + currentMagnitude);

        // Locate the zero crossing between the two samples, then measure it against
        // the nearest predicted boundary (phase 0), normalised to ±0.5 bit. The tone
        // changes on a sample boundary, so the interpolated crossing is offset by half
        // a sample: without it a nominal clock reports a permanent -0.5 sample bias.
        double crossing = previousPhase + ((fraction + 0.5) * step) - _softValueDelayBits;
        double error = crossing - Math.Round(crossing);

        TimingError = error;
        _phase = Wrap(_phase - (PhaseGain * error));
        _bitPeriod = Math.Clamp(
            _bitPeriod + (_periodGain * error * _bitPeriod),
            _nominalBitPeriod * (1.0 - PullInRange),
            _nominalBitPeriod * (1.0 + PullInRange));
        TransitionsSeen++;

        _consecutiveLockedTransitions = Math.Abs(error) <= LockThreshold
            ? _consecutiveLockedTransitions + 1
            : 0;
        Locked = _consecutiveLockedTransitions >= LockTransitions;
    }

    private static double Wrap(double phase)
    {
        if (phase >= 1.0)
        {
            return phase - 1.0;
        }

        return phase < 0.0 ? phase + 1.0 : phase;
    }
}
