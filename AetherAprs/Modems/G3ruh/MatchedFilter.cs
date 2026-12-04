// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems.G3ruh;

/// <summary>
/// The matched filter for the G3RUH baseband pulse (ADR-0018): a windowed integrator whose
/// length is one symbol, which is the matched filter for the raised-cosine edged level the
/// modulator emits.
/// </summary>
/// <remarks>
/// <para>
/// Unlike AFSK, G3RUH specifies the transmitted pulse shape, so this filter is genuinely
/// matched rather than a generic band-pass (ADR-0018). A boxcar over one symbol integrates
/// the symbol's energy and rejects the wideband noise above the symbol rate, which is the
/// dominant impairment on a marginal 9600 path. The raised-cosine modulator edges make the
/// rectangular integrate-and-dump a close match: the edge sits inside the symbol, so the
/// integrator still lands on the symbol's level at its centre.
/// </para>
/// <para>
/// The filter is causal and reports its own group delay so the symbol-timing loop can hold a
/// bit boundary for the length of the window before reading the bit it describes.
/// </para>
/// </remarks>
public sealed class MatchedFilter
{
    private readonly float[] _window;
    private readonly double _inverseLength;
    private int _index;

    /// <summary>
    /// Initializes a new instance of <see cref="MatchedFilter"/>.
    /// </summary>
    /// <param name="profile">The mode profile supplying the symbol rate.</param>
    /// <param name="sampleRate">The rate the samples arrive at.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="profile"/> is null.</exception>
    public MatchedFilter(ModemProfile profile, SampleRate sampleRate)
    {
        ArgumentNullException.ThrowIfNull(profile);

        double samplesPerBit = (double)sampleRate.Value / profile.Baud.Value;

        // A whole-symbol boxcar, rounded down: one sample too long smears the centre symbol
        // with both of its neighbours, which is what costs frames at a non-integer
        // samples-per-symbol such as the 44.1 kHz rate over the 9600 baud symbol.
        int length = Math.Max(2, (int)Math.Floor(samplesPerBit));
        _window = new float[length];
        _inverseLength = 1.0 / length;

        // A causal boxcar of length L delays its output by (L − 1) / 2 samples relative to the
        // signal it describes.
        GroupDelaySamples = (length - 1) / 2.0;
    }

    /// <summary>The number of samples the filter averages over.</summary>
    public int Length => _window.Length;

    /// <summary>
    /// The delay between a sample arriving and the instant the filtered value describes, in
    /// samples. The symbol-timing loop subtracts it so a delayed transition is not read as a
    /// timing error.
    /// </summary>
    public double GroupDelaySamples { get; }

    /// <summary>Filters one sample and returns the windowed mean the sample completes.</summary>
    /// <param name="sample">The next input sample.</param>
    /// <returns>The filtered value, averaged over the last symbol.</returns>
    public float Process(float sample)
    {
        _window[_index] = sample;
        _index = _index + 1 == _window.Length ? 0 : _index + 1;

        double sum = 0.0;
        foreach (float value in _window)
        {
            sum += value;
        }

        return (float)(sum * _inverseLength);
    }

    /// <summary>Clears the delay window so a new session starts from silence.</summary>
    public void Reset()
    {
        Array.Clear(_window);
        _index = 0;
    }
}
