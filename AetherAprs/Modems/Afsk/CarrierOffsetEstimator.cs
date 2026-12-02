// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems.Afsk;

/// <summary>
/// Measures how far the received tone pair sits from where the profile expects it
/// (ADR-0004).
///
/// The measurement is the rotation of the correlator's own phase between two symbols that
/// carry the same tone. The correlator reports the signal's phase at the sample it was
/// given, so the rotation between two decisions is the signal's own frequency; subtracting
/// the rotation the reference accounts for leaves the part it got wrong. The estimate is
/// fed back by shifting the correlator's reference, which is why what the loop follows is
/// the residual rather than the absolute error.
///
/// Acquisition is the first such measurement: the rotation is unambiguous up to
/// <c>sampleRate / (2 * symbolPeriod)</c>, which at 1200 baud and 48 kHz is ±600 Hz, five
/// times the widest offset a profile allows. ADR-0004's hypothesis bank exists to
/// disambiguate beyond that range; with this estimator's range it would only add cost, and
/// the bank stays the fallback if a profile ever needs it.
///
/// A measurement is taken only inside a run of equal tones, and only from an interval with
/// at least one more symbol of the same tone on either side of it. The correlator integrates
/// over two symbols and reads the result half a symbol late, so the first and the last symbol
/// of a run each have a window that reaches across a tone change and reports a mixture of both
/// tones, whose phase is not the phase of either. The interior of a run measures the carrier
/// to a fraction of a hertz; the edges measure it tens of hertz wrong, which is the entire
/// error budget of this estimator.
/// </summary>
public sealed class CarrierOffsetEstimator
{
    /// <summary>
    /// The fraction of the lower tone that bounds a reportable offset. Beyond it the two
    /// tones overlap each other's pass band and the decision itself is unreliable, so a
    /// number measured there would be a wild guess dressed as a measurement.
    /// </summary>
    private const double BoundFraction = 0.1;

    /// <summary>
    /// How many measurements the estimate is the middle of.
    /// </summary>
    /// <remarks>
    /// Every measurement is now taken from the interior of a run, where it reads the carrier
    /// to a fraction of a hertz, so the window is what averages the last few of them rather
    /// than what rejects the wrong ones. The middle still guards the estimate against the
    /// occasional measurement the front end misplaces, and nine of them are little enough
    /// lag that a station drifting a tenth of a hertz a symbol is followed inside a hertz.
    /// The window fills within the opening flag.
    /// </remarks>
    private const int EstimateWindow = 9;

    /// <summary>How many measurements prove the estimate.</summary>
    private const int LockObservations = 8;

    /// <summary>
    /// How many equal, usable tones in a row the interval being measured needs behind it.
    /// The correlator's window spans two symbols, so the first symbol of a run holds one
    /// tone and part of the one before it; three symbols guarantee the interval's own two
    /// are not that one.
    /// </summary>
    private const int PureRun = 3;

    /// <summary>One full turn, the phase the correlator reports modulo.</summary>
    private const double TwoPi = 2.0 * Math.PI;

    private readonly SampleRate _sampleRate;
    private readonly double _samplesPerBit;
    private readonly double _boundHertz;
    private readonly double _markHertz;
    private readonly double _spaceHertz;

    private readonly double[] _markRecent = new double[EstimateWindow];
    private readonly double[] _spaceRecent = new double[EstimateWindow];
    private readonly double[] _sorted = new double[EstimateWindow];

    private double _estimate;
    private int _observations;
    private int _markCount;
    private int _markIndex;
    private int _spaceCount;
    private int _spaceIndex;
    private bool _seeded;

    private bool _hasPrevious;
    private bool _previousToneMark;
    private int _run;
    private long _previousIndex;
    private double _previousPhase;
    private double _previousApplied;

    // The interval ending at the previous decision, measured but not yet trusted. It lies
    // inside a pure run only if the symbol after it carries the same tone, and that symbol
    // has not arrived yet.
    private bool _pending;
    private bool _pendingToneMark;
    private double _pendingHertz;

    /// <summary>
    /// Initializes a new instance of <see cref="CarrierOffsetEstimator"/>.
    /// </summary>
    /// <param name="profile">The mode profile supplying the tone pair and symbol rate.</param>
    /// <param name="sampleRate">The rate the samples arrive at.</param>
    /// <exception cref="ArgumentNullException"><paramref name="profile"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The profile has no two-tone pair, so there is no tone pair to measure a shift of.
    /// </exception>
    public CarrierOffsetEstimator(ModemProfile profile, SampleRate sampleRate)
    {
        ArgumentNullException.ThrowIfNull(profile);

        double mark = profile.MarkFrequency.Value;
        double space = profile.SpaceFrequency.Value;
        if (mark <= 0.0 || space <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile),
                profile,
                "A carrier offset estimator needs a profile with a mark and a space tone.");
        }

        _sampleRate = sampleRate;
        _samplesPerBit = (double)sampleRate.Value / profile.Baud.Value;
        _markHertz = mark;
        _spaceHertz = space;
        _boundHertz = BoundFraction * Math.Min(mark, space);
        Bound = Hertz.From(_boundHertz);
    }

    /// <summary>The widest offset this profile can report, either side of nominal.</summary>
    public Hertz Bound { get; }

    /// <summary>The offset the estimate currently believes in.</summary>
    public FrequencyOffset Estimate => FrequencyOffset.From(_estimate);

    /// <summary>
    /// Whether the estimate has been confirmed often enough to be reported as a tuned
    /// signal, and still lies inside the profile's bound.
    /// </summary>
    public bool Locked => _seeded && _observations >= LockObservations && Estimate.IsWithin(Bound);

    /// <summary>
    /// Reports one decided symbol.
    /// </summary>
    /// <param name="markPhase">
    /// The phase the correlator's mark arm reported for this symbol, in radians.
    /// </param>
    /// <param name="spacePhase">The phase the correlator's space arm reported.</param>
    /// <param name="toneIsMark">Whether the symbol was decided as mark.</param>
    /// <param name="sampleIndex">The sample the decision was taken at.</param>
    /// <param name="applied">
    /// The shift the correlator's references are currently moved by. The measurement is
    /// relative to it, so it is added back to name the offset from nominal.
    /// </param>
    /// <param name="usable">
    /// Whether this symbol is one the phase can be read from at all: a symbol with no
    /// decision margin, a window holding two tones, or a decision taken off the eye centre
    /// carries no phase worth measuring. An unusable symbol also breaks the run of equal
    /// tones, because it may be the symbol on the other side of a tone change.
    /// </param>
    public void Observe(
        double markPhase,
        double spacePhase,
        bool toneIsMark,
        long sampleIndex,
        FrequencyOffset applied,
        bool usable)
    {
        double phase = toneIsMark ? markPhase : spacePhase;
        bool sameTone = _hasPrevious && toneIsMark == _previousToneMark;
        int run = usable ? (sameTone ? _run + 1 : 1) : 0;

        // A measurement is only taken inside a run of equal tones, on both sides of the
        // interval: the correlator's window spans two symbols, so the first symbol of a run
        // still holds part of the tone before it and the last still holds part of the tone
        // after it, and either reads tens of hertz off. The run behind the interval is
        // counted as it arrives; the symbol ahead of it is what the pending interval waits
        // for, and only this symbol can tell whether it came.
        if (_pending)
        {
            if (usable && sameTone && applied.Value == _previousApplied)
            {
                Update(_pendingHertz, _pendingToneMark);
            }

            _pending = false;
        }

        if (usable && sameTone && run >= PureRun && applied.Value == _previousApplied)
        {
            _pending = TryMeasure(phase, sampleIndex, toneIsMark, applied, out _pendingHertz);
            _pendingToneMark = toneIsMark;
        }

        _run = run;
        _hasPrevious = true;
        _previousToneMark = toneIsMark;
        _previousIndex = sampleIndex;
        _previousPhase = phase;
        _previousApplied = applied.Value;
    }

    /// <summary>Forgets the estimate and everything measured so far.</summary>
    public void Reset()
    {
        _estimate = 0.0;
        _observations = 0;
        _markCount = 0;
        _markIndex = 0;
        _spaceCount = 0;
        _spaceIndex = 0;
        _seeded = false;
        _hasPrevious = false;
        _previousToneMark = false;
        _run = 0;
        _previousIndex = 0;
        _previousPhase = 0.0;
        _previousApplied = 0.0;
        _pending = false;
        _pendingToneMark = false;
        _pendingHertz = 0.0;
    }

    private bool TryMeasure(
        double phase,
        long sampleIndex,
        bool toneIsMark,
        FrequencyOffset applied,
        out double absoluteHertz)
    {
        absoluteHertz = 0.0;

        long samples = sampleIndex - _previousIndex;
        double symbols = samples / _samplesPerBit;
        if (symbols < 0.75 || symbols > 1.25)
        {
            // A decision pair a fraction of a symbol apart is one symbol decided twice, and
            // its rotation says nothing about the carrier.
            return false;
        }

        double reference = toneIsMark
            ? _markHertz + applied.Value
            : _spaceHertz + applied.Value;
        double expected = TwoPi * reference * samples / _sampleRate.Value;

        // The correlator's phase is only defined modulo one turn, so a half symbol is the
        // widest rotation a single symbol can account for.
        double rotation = Wrap(phase - _previousPhase - expected);
        absoluteHertz = (rotation * _sampleRate.Value / (TwoPi * samples)) + applied.Value;
        return true;
    }

    private void Update(double absoluteHertz, bool toneIsMark)
    {
        // A measurement outside the bound is not an offset this receiver can pull in, and
        // reporting it would be worse than reporting nothing.
        if (Math.Abs(absoluteHertz) > _boundHertz)
        {
            return;
        }

        if (toneIsMark)
        {
            _markRecent[_markIndex] = absoluteHertz;
            _markIndex = _markIndex + 1 == _markRecent.Length ? 0 : _markIndex + 1;
            if (_markCount < _markRecent.Length)
            {
                _markCount++;
            }
        }
        else
        {
            _spaceRecent[_spaceIndex] = absoluteHertz;
            _spaceIndex = _spaceIndex + 1 == _spaceRecent.Length ? 0 : _spaceIndex + 1;
            if (_spaceCount < _spaceRecent.Length)
            {
                _spaceCount++;
            }
        }

        _seeded = true;
        _observations++;
        _estimate = Combine();
    }

    /// <summary>
    /// The middle of each tone's recent measurements, averaged. Each tone is measured
    /// against its own reference, and what the pre-filter leaves of the other tone leans on
    /// the two measurements in opposite directions; averaging the two middle values cancels
    /// that lean while a single mean over all of them would follow whichever tone the data
    /// happened to hold longest.
    /// </summary>
    private double Combine()
    {
        double estimate;
        if (_markCount > 0 && _spaceCount > 0)
        {
            estimate = 0.5 * (Median(_markRecent, _markCount) + Median(_spaceRecent, _spaceCount));
        }
        else if (_markCount > 0)
        {
            estimate = Median(_markRecent, _markCount);
        }
        else if (_spaceCount > 0)
        {
            estimate = Median(_spaceRecent, _spaceCount);
        }
        else
        {
            estimate = 0.0;
        }

        return Math.Clamp(estimate, -_boundHertz, _boundHertz);
    }

    /// <summary>
    /// The middle of a window of measurements. The gate above already keeps a tone change out
    /// of the window, so what the middle is for is the one measurement the front end places
    /// badly: it is dropped instead of being averaged in.
    /// </summary>
    private double Median(double[] window, int count)
    {
        Array.Copy(window, _sorted, count);
        Array.Sort(_sorted, 0, count);

        int middle = count / 2;
        return count % 2 == 0
            ? 0.5 * (_sorted[middle - 1] + _sorted[middle])
            : _sorted[middle];
    }

    /// <summary>Maps a phase difference onto the half-open turn around zero.</summary>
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
