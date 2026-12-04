// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.G3ruh;

using Xunit;

namespace AetherAprs.Tests.Modems.G3ruh;

/// <summary>
/// The baseband modulator produces the shaped bipolar baseband waveform the radio's FM
/// stage turns into ±4.8 kHz deviation (ADR-0018). It is not AFSK: there is no tone pair,
/// only a zero-centred level the radio's modulator converts to a frequency excursion.
/// </summary>
/// <remarks>
/// The ±4800 Hz deviation lives in the profile, because it is a property of the radio's FM
/// stage, not of the audio the phone emits: the audio is a full-scale ±1 baseband signal and
/// the radio maps that to the excursion. A real-valued sinusoid cannot carry a signed
/// instantaneous frequency (a real signal's analytic frequency is always non-negative), which
/// is why the mode is baseband and the deviation is declared rather than measured here.
/// </remarks>
public sealed class BasebandModulatorTests
{
    private const int SampleRateHz = 48000;

    private static readonly SampleRate Rate = SampleRate.FromDevice(SampleRateHz);

    private static readonly ModemProfile Profile = ModemProfiles.For(ModemMode.G3Ruh_9600);

    [Fact]
    public void TheSpectrumIsCentredOnBaseband()
    {
        // A balanced bit stream has no DC: the shaped waveform's mean sits at zero, which
        // is what "centred on baseband" means for a bipolar baseband signal. A run of one
        // polarity would carry a DC term and the mean would be non-zero.
        byte[] balanced = BuildBalancedBits(2048);

        float[] samples = new BasebandFskModulator(Profile).Modulate(balanced, Rate);

        double mean = Mean(samples);

        Assert.True(
            Math.Abs(mean) < 0.02,
            $"The baseband waveform's mean was {mean:0.0000}, not centred on zero.");
    }

    [Fact]
    public void AMarkAndASpace_AreSymmetricAboutZero()
    {
        // Isolate the two decision levels by driving the shaper directly with a run of
        // marks and a run of spaces. The shaper maps them to +amplitude and −amplitude:
        // symmetric about zero, the two levels the radio's FM stage turns into ±deviation.
        BasebandFskModulator modulator = new(Profile);
        double[] marks = FillLevels(512, +1.0);
        double[] spaces = FillLevels(512, -1.0);

        float[] markWave = modulator.ShapeLevels(marks, Rate, amplitude: 0.9);
        float[] spaceWave = modulator.ShapeLevels(spaces, Rate, amplitude: 0.9);

        double markLevel = Mean(markWave);
        double spaceLevel = Mean(spaceWave);
        double amplitude = Math.Max(Math.Abs(markLevel), Math.Abs(spaceLevel));

        Assert.True(
            Math.Abs(markLevel + spaceLevel) < 0.02,
            $"Mark {markLevel:0.000} and space {spaceLevel:0.000} were not symmetric about zero.");
        Assert.True(
            Math.Abs(markLevel - 0.9) < 0.02 && Math.Abs(spaceLevel + 0.9) < 0.02,
            $"The decision levels were {markLevel:0.000} and {spaceLevel:0.000}, not ±0.9.");
        Assert.True(amplitude > 0.5, $"The signal amplitude {amplitude:0.000} was too small to carry a symbol.");

        // The deviation is the mode's data, not a literal in the modulator (ADR-0007): this
        // is the excursion the radio applies to the ±1 baseband the modulator emits.
        Assert.Equal(4800.0, Profile.Deviation.Value);
    }

    [Fact]
    public void TheOutputIsBounded()
    {
        Random random = new(20261207);
        byte[] bits = new byte[4096];
        for (int index = 0; index < bits.Length; index++)
        {
            bits[index] = (byte)random.Next(2);
        }

        float[] samples = new BasebandFskModulator(Profile).Modulate(bits, Rate, amplitude: 0.9);

        foreach (float sample in samples)
        {
            Assert.True(
                Math.Abs(sample) <= 1.0,
                $"A sample of {sample} exceeded ±1.0 and could clip invisibly downstream.");
        }
    }

    private static double Mean(ReadOnlySpan<float> samples)
    {
        double sum = 0.0;
        foreach (float sample in samples)
        {
            sum += sample;
        }

        return samples.Length == 0 ? 0.0 : sum / samples.Length;
    }

    private static double[] FillLevels(int count, double value)
    {
        double[] levels = new double[count];
        Array.Fill(levels, value);
        return levels;
    }

    private static byte[] BuildBalancedBits(int count)
    {
        byte[] bits = new byte[count];
        for (int index = 0; index < count; index++)
        {
            bits[index] = (byte)(index & 1);
        }

        return bits;
    }
}
