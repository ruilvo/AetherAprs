// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;

using Xunit;

namespace AetherAprs.Tests.Modems.Afsk;

/// <summary>
/// The front end of the AFSK demodulator: the band-pass pre-filter and the tone
/// correlator (ADR-0003). Each test states one channel condition the front end must
/// survive, because the demodulator's whole error budget is spent here.
/// </summary>
public class ToneCorrelatorTests
{
    private const int AudioSampleRateHz = 48000;

    /// <summary>
    /// The lowest confidence that still counts as a decision. A matched tone window
    /// scores far above it and a noise window far below; the gap is what makes the
    /// bit decision a measurement instead of a guess.
    /// </summary>
    private const float DecisionThreshold = 0.4f;

    private static readonly SampleRate AudioRate = SampleRate.FromDevice(AudioSampleRateHz);
    private static readonly ModemProfile Bell202 = ModemProfiles.For(ModemMode.Bell202_1200);

    [Theory]
    [InlineData(1200.0)]
    [InlineData(2200.0)]
    public void TonesAreSeparated_AtTheProfileFrequencies(double frequency)
    {
        ToneCorrelator correlator = new(Bell202, AudioRate);

        (float softValue, float confidence) = Correlate(correlator, Tone(frequency, 400));

        bool expectsMark = frequency == Bell202.MarkFrequency.Value;
        Assert.True(
            expectsMark ? softValue > 0.5f : softValue < -0.5f,
            $"A {frequency} Hz tone produced a soft value of {softValue}.");
        Assert.True(
            confidence > DecisionThreshold,
            $"A {frequency} Hz tone produced a confidence of {confidence}.");
    }

    [Theory]
    [InlineData(1160.0)]
    [InlineData(1240.0)]
    public void A40HzOffset_StillDecidesCorrectly(double frequency)
    {
        ToneCorrelator correlator = new(Bell202, AudioRate);

        (float softValue, float confidence) = Correlate(correlator, Tone(frequency, 400));

        Assert.True(softValue > 0.5f, $"A mark tone offset to {frequency} Hz produced {softValue}.");
        Assert.True(
            confidence > DecisionThreshold,
            $"A mark tone offset to {frequency} Hz produced a confidence of {confidence}.");
    }

    [Theory]
    [InlineData(1200.0)]
    [InlineData(2200.0)]
    public void ABandLimitedChannel_StillDecides(double frequency)
    {
        float[] tone = Tone(frequency, 400);

        // Two passes through the pre-filter: the cascade's own pass band, applied
        // twice, is the worst band limiting a receiver is expected to survive.
        BandPassFilter firstPass = new(Bell202, AudioRate);
        float[] once = new float[tone.Length];
        firstPass.Process(tone, once);

        BandPassFilter secondPass = new(Bell202, AudioRate);
        float[] twice = new float[once.Length];
        secondPass.Process(once, twice);

        ToneCorrelator correlator = new(Bell202, AudioRate);

        (float softValue, float confidence) = Correlate(correlator, twice);

        bool expectsMark = frequency == Bell202.MarkFrequency.Value;
        Assert.True(
            expectsMark ? softValue > 0.5f : softValue < -0.5f,
            $"A filter-limited {frequency} Hz tone produced a soft value of {softValue}.");
        Assert.True(
            confidence > DecisionThreshold,
            $"A filter-limited {frequency} Hz tone produced a confidence of {confidence}.");
    }

    [Fact]
    public void WhiteNoise_ProducesLowConfidence()
    {
        ToneCorrelator correlator = new(Bell202, AudioRate);

        // A fixed seed keeps the channel model reproducible; the assertion is on the
        // mean over many windows because one noise window can score high by chance.
        Random random = new(20261202);
        int sampleCount = correlator.WindowSamples * 100;
        List<float> confidences = [];
        for (int index = 0; index < sampleCount; index++)
        {
            float noise = (float)((random.NextDouble() * 2.0) - 1.0);
            (_, float confidence) = correlator.Correlate(noise);

            if (index >= correlator.WindowSamples)
            {
                confidences.Add(confidence);
            }
        }

        float mean = 0f;
        float peak = 0f;
        foreach (float confidence in confidences)
        {
            mean += confidence;
            peak = Math.Max(peak, confidence);
        }

        mean /= confidences.Count;

        Assert.True(mean < DecisionThreshold / 2f, $"Noise confidence averaged {mean}.");
        Assert.True(peak < DecisionThreshold, $"One noise window reached {peak}.");
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void EveryProductionRate_KeepsThePassBandStable(int sampleRateHz)
    {
        SampleRate sampleRate = SampleRate.FromDevice(sampleRateHz);
        foreach (ModemMode mode in Enum.GetValues<ModemMode>())
        {
            ModemProfile profile = ModemProfiles.For(mode);
            if (profile.MarkFrequency.Value <= 0.0 || profile.SpaceFrequency.Value <= 0.0)
            {
                // A baseband profile has no pass band to place (ADR-0018).
                continue;
            }

            BandPassFilter filter = new(profile, sampleRate);

            Assert.InRange(filter.PoleRadius, 0.5, 0.9999);
            Assert.InRange(
                filter.CentreFrequencyHz,
                profile.MarkFrequency.Value,
                profile.SpaceFrequency.Value);
        }
    }

    [Fact]
    public void Filter_AttenuatesAToneFarOutsideThePassBand()
    {
        // The first 512 samples are the filter's own transient, not the steady state.
        const int Transient = 512;
        float[] inside = Tone(1700.0, 4096);
        float[] outside = Tone(6000.0, 4096);

        BandPassFilter filter = new(Bell202, AudioRate);
        float[] insideFiltered = new float[inside.Length];
        float[] outsideFiltered = new float[outside.Length];
        filter.Process(inside, insideFiltered);
        filter.Process(outside, outsideFiltered);

        double insideLevel = Level(insideFiltered, Transient);
        double outsideLevel = Level(outsideFiltered, Transient);

        Assert.True(
            outsideLevel < insideLevel / 5.0,
            $"A 6 kHz tone came through at {outsideLevel} against {insideLevel} in band.");
    }

    [Fact]
    public void Filter_Reset_MatchesAFreshInstance()
    {
        float[] tone = Tone(1700.0, 400);

        BandPassFilter reused = new(Bell202, AudioRate);
        float[] scratch = new float[tone.Length];
        reused.Process(tone, scratch);
        reused.Reset();
        float[] afterReset = new float[tone.Length];
        reused.Process(tone, afterReset);

        BandPassFilter fresh = new(Bell202, AudioRate);
        float[] expected = new float[tone.Length];
        fresh.Process(tone, expected);

        Assert.Equal(expected, afterReset);
    }

    [Fact]
    public void Shift_Reset_ReturnsTheReferencesToTheProfilesTonePair()
    {
        float[] tone = Tone(1200.0, 400);

        ToneCorrelator reused = new(Bell202, AudioRate);
        reused.ShiftBy(FrequencyOffset.From(60.0));
        Correlate(reused, tone);
        reused.Reset();
        (float softAfterReset, _) = Correlate(reused, tone);

        ToneCorrelator fresh = new(Bell202, AudioRate);
        (float softFresh, _) = Correlate(fresh, tone);

        Assert.Equal(FrequencyOffset.Zero, reused.AppliedOffset);
        Assert.Equal(softFresh, softAfterReset, 6);
    }

    private static float[] Tone(double frequency, int sampleCount)
    {
        float[] samples = new float[sampleCount];
        for (int index = 0; index < sampleCount; index++)
        {
            samples[index] = (float)(0.5 * Math.Sin(2.0 * Math.PI * frequency * index / AudioSampleRateHz));
        }

        return samples;
    }

    private static (float SoftValue, float Confidence) Correlate(ToneCorrelator correlator, float[] samples)
    {
        (float softValue, float confidence) = (0f, 0f);
        foreach (float sample in samples)
        {
            (softValue, confidence) = correlator.Correlate(sample);
        }

        return (softValue, confidence);
    }

    private static double Level(float[] samples, int skip)
    {
        double total = 0.0;
        for (int index = skip; index < samples.Length; index++)
        {
            total += samples[index] * samples[index];
        }

        return Math.Sqrt(total / (samples.Length - skip));
    }
}
