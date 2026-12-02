// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;

using Xunit;

namespace AetherAprs.Tests.Modems.Afsk;

/// <summary>
/// Carrier offset estimation (ADR-0004): a receiver that is a few tens of hertz off, or
/// a transmitter whose tones are, must be measured rather than silently tolerated. Each
/// test states one offset condition the estimator must report honestly.
/// </summary>
public class CarrierOffsetEstimatorTests
{
    private const int AudioSampleRateHz = 48000;

    /// <summary>How far a reported offset may sit from the offset the signal carries.</summary>
    private const double EstimateToleranceHz = 5.0;

    private static readonly SampleRate AudioRate = SampleRate.FromDevice(AudioSampleRateHz);
    private static readonly ModemProfile Bell202 = ModemProfiles.For(ModemMode.Bell202_1200);

    [Theory]
    [InlineData(-40.0)]
    [InlineData(-20.0)]
    [InlineData(0.0)]
    [InlineData(20.0)]
    [InlineData(40.0)]
    public void AKnownOffset_IsEstimatedWithinFiveHertz(double offsetHertz)
    {
        float[] samples = ToneStream(
            symbolCount: 400,
            offsetAt: _ => offsetHertz,
            seed: 7);
        AfskDemodulator demodulator = new(AudioRate, Bell202);

        demodulator.Process(samples);

        Assert.InRange(
            demodulator.EstimatedOffset.Value,
            offsetHertz - EstimateToleranceHz,
            offsetHertz + EstimateToleranceHz);
    }

    [Fact]
    public void ADriftingOffset_IsTracked()
    {
        const double DriftHertz = 10.0;
        const int DriftSymbols = 100;

        // The transmitter walks 10 Hz across the first hundred symbols and then holds,
        // which is what a station that warms up and settles looks like.
        float[] samples = ToneStream(
            symbolCount: 400,
            offsetAt: symbol => DriftHertz * Math.Min(symbol, DriftSymbols) / DriftSymbols,
            seed: 11);
        AfskDemodulator demodulator = new(AudioRate, Bell202);

        demodulator.Process(samples);

        Assert.InRange(
            demodulator.EstimatedOffset.Value,
            DriftHertz - EstimateToleranceHz,
            DriftHertz + EstimateToleranceHz);
    }

    [Fact]
    public void AnOffsetBeyondTheProfileBound_IsNotReportedAsATunedSignal()
    {
        float[] samples = ToneStream(
            symbolCount: 400,
            offsetAt: _ => 300.0,
            seed: 13);
        AfskDemodulator demodulator = new(AudioRate, Bell202);

        demodulator.Process(samples);

        Assert.True(
            Math.Abs(demodulator.EstimatedOffset.Value) <= demodulator.OffsetBound.Value,
            $"An offset of {demodulator.EstimatedOffset.Value} Hz exceeds the bound.");
        Assert.False(demodulator.OffsetLocked);
    }

    [Fact]
    public void ACleanSignal_ReportsTuningLock()
    {
        float[] samples = ToneStream(symbolCount: 400, offsetAt: _ => 0.0, seed: 17);
        AfskDemodulator demodulator = new(AudioRate, Bell202);

        demodulator.Process(samples);

        Assert.True(demodulator.OffsetLocked);
    }

    [Fact]
    public void Reset_ClearsTheEstimate()
    {
        float[] samples = ToneStream(symbolCount: 400, offsetAt: _ => 40.0, seed: 19);
        AfskDemodulator demodulator = new(AudioRate, Bell202);
        demodulator.Process(samples);
        Assert.InRange(demodulator.EstimatedOffset.Value, 35.0, 45.0);

        demodulator.Reset();

        Assert.Equal(0.0, demodulator.EstimatedOffset.Value);
        Assert.False(demodulator.OffsetLocked);
    }

    /// <summary>
    /// A continuous-phase AFSK signal whose tone pair is shifted by an offset that may
    /// change from symbol to symbol. Phase is accumulated across symbols, so the result
    /// is the waveform a transmitter produces, not a splice of two tones.
    /// </summary>
    private static float[] ToneStream(int symbolCount, Func<int, double> offsetAt, int seed)
    {
        Random random = new(seed);
        bool[] tones = new bool[symbolCount];
        bool mark = true;
        for (int symbol = 0; symbol < symbolCount; symbol++)
        {
            if (random.Next(2) == 0)
            {
                mark = !mark;
            }

            tones[symbol] = mark;
        }

        double samplesPerBit = (double)AudioSampleRateHz / Bell202.Baud.Value;
        int totalSamples = (int)Math.Ceiling(symbolCount * samplesPerBit);
        float[] samples = new float[totalSamples];

        double phase = 0.0;
        for (int index = 0; index < totalSamples; index++)
        {
            int symbol = Math.Min((int)(index / samplesPerBit), symbolCount - 1);
            double tone = tones[symbol] ? Bell202.MarkFrequency.Value : Bell202.SpaceFrequency.Value;
            phase += 2.0 * Math.PI * (tone + offsetAt(symbol)) / AudioSampleRateHz;
            samples[index] = (float)(0.5 * Math.Sin(phase));
        }

        return samples;
    }
}
