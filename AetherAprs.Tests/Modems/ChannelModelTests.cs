// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;

using Xunit;

namespace AetherAprs.Tests.Modems;

public class ChannelModelTests
{
    private const int AudioSampleRateHz = 48000;

    private static readonly SampleRate AudioRate = SampleRate.FromDevice(AudioSampleRateHz);
    private static readonly ModemProfile Bell202 = ModemProfiles.For(ModemMode.Bell202_1200);
    private static readonly AfskModulator Modulator = new(Bell202);

    [Fact]
    public void TheSameSeed_ProducesTheSameSignal()
    {
        // Determinism is what makes every measurement built on this harness repeatable.
        float[] clean = Modulate(SyntheticFrames.Beacon);
        ChannelModel first = Impaired(seed: 20261202);
        ChannelModel second = Impaired(seed: 20261202);

        Assert.Equal(first.Apply(clean), second.Apply(clean));
    }

    [Fact]
    public void ADifferentSeed_ProducesADifferentSignal()
    {
        float[] clean = Modulate(SyntheticFrames.Beacon);

        float[] first = Impaired(seed: 20261202).Apply(clean);
        float[] second = Impaired(seed: 7).Apply(clean);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void HigherSnr_ProducesLowerError()
    {
        // A monotonicity check on the instrument itself: with the offset, the fading and
        // the clock error switched off, the only difference from the clean signal is the
        // noise, and less noise must mean less error.
        float[] clean = Modulate(SyntheticFrames.Alphanumeric);

        double atTwentyDb = ErrorAgainst(clean, snrDb: 20.0);
        double atTenDb = ErrorAgainst(clean, snrDb: 10.0);
        double atZeroDb = ErrorAgainst(clean, snrDb: 0.0);

        Assert.True(atTwentyDb < atTenDb, $"20 dB error {atTwentyDb} is not below 10 dB error {atTenDb}.");
        Assert.True(atTenDb < atZeroDb, $"10 dB error {atTenDb} is not below 0 dB error {atZeroDb}.");
        Assert.True(atTwentyDb > 0.0, "The channel added no noise at all.");
    }

    [Fact]
    public void ACarrierOffsetMovesTheToneWithoutMirroringIt()
    {
        // A real signal shifted by multiplying it with a cosine would carry the tone at
        // both the new frequency and its mirror. The channel shifts the analytic signal,
        // so the energy lands on one side only.
        float[] tone = Tone(Hertz.From(1500.0), sampleCount: 16384);
        ChannelModel channel = new(AudioRate, seed: 1, snrDb: 100.0, carrierOffset: FrequencyOffset.From(200.0));

        float[] shifted = channel.Apply(tone);

        double aboveTheTone = PowerAround(shifted, 1700.0);
        double belowTheTone = PowerAround(shifted, 1300.0);
        Assert.True(
            aboveTheTone > belowTheTone * 100.0,
            $"Offset 200 Hz put {aboveTheTone:E3} at 1700 Hz and {belowTheTone:E3} at 1300 Hz.");
    }

    [Fact]
    public void ASynthesisedFrame_DecodesThroughAnImpairedChannel()
    {
        // The harness earns its place by carrying a real frame through it: 20 dB in
        // 3 kHz, a 30 Hz offset, a 0.4 % clock error and no fading.
        byte[] payload = SyntheticFrames.Beacon.ToArray();
        ChannelModel channel = new(
            AudioRate,
            seed: 7,
            snrDb: 20.0,
            carrierOffset: FrequencyOffset.From(-30.0),
            sampleRateError: -0.004,
            bandwidth: Hertz.From(3000.0));

        float[] received = channel.Apply(Modulate(payload));

        AfskDemodulator demodulator = new(AudioRate, Bell202);
        List<byte[]> frames = [.. demodulator.Process(received), .. demodulator.Flush()];

        Assert.Contains(frames, frame => frame.AsSpan().SequenceEqual(payload));
    }

    [Fact]
    public void Noise_IsReproducibleAndNotEmpty()
    {
        ChannelModel first = new(AudioRate, seed: 99, snrDb: 10.0);
        ChannelModel second = new(AudioRate, seed: 99, snrDb: 10.0);

        float[] noise = first.Noise(4096);

        Assert.Equal(noise, second.Noise(4096));
        Assert.True(SignalPower(noise) > 0.0, "The channel produced silence where noise was asked for.");
    }

    [Fact]
    public void ANoiseBandwidthOfZero_IsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChannelModel(
            AudioRate, seed: 1, bandwidth: Hertz.Zero));

    [Fact]
    public void ANonFiniteSampleRateError_IsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChannelModel(
            AudioRate, seed: 1, sampleRateError: double.NaN));

    private static ChannelModel Impaired(int seed) => new(
        AudioRate,
        seed,
        snrDb: 10.0,
        carrierOffset: FrequencyOffset.From(25.0),
        sampleRateError: 0.005,
        bandwidth: Hertz.From(3000.0),
        fading: FadingModel.TwoTap);

    private static float[] Modulate(ReadOnlySpan<byte> payload) =>
        Modulator.Modulate(HdlcFramer.Encode(payload), AudioRate);

    private static double ErrorAgainst(float[] clean, double snrDb)
    {
        ChannelModel channel = new(AudioRate, seed: 20261202, snrDb: snrDb);
        float[] received = channel.Apply(clean);

        double sum = 0.0;
        for (int index = 0; index < clean.Length; index++)
        {
            double difference = received[index] - clean[index];
            sum += difference * difference;
        }

        return Math.Sqrt(sum / clean.Length);
    }

    private static float[] Tone(Hertz frequency, int sampleCount)
    {
        float[] tone = new float[sampleCount];
        double increment = 2.0 * Math.PI * frequency.Value / AudioSampleRateHz;
        for (int index = 0; index < sampleCount; index++)
        {
            tone[index] = (float)(0.5 * Math.Cos(increment * index));
        }

        return tone;
    }

    private static double PowerAround(float[] signal, double frequency)
    {
        // A one-bin correlation is enough to say which side of the original tone the
        // energy landed on.
        double increment = 2.0 * Math.PI * frequency / AudioSampleRateHz;
        double inPhase = 0.0;
        double quadrature = 0.0;
        for (int index = 0; index < signal.Length; index++)
        {
            inPhase += signal[index] * Math.Cos(increment * index);
            quadrature += signal[index] * Math.Sin(increment * index);
        }

        return ((inPhase * inPhase) + (quadrature * quadrature)) / signal.Length;
    }

    private static double SignalPower(float[] signal)
    {
        double sum = 0.0;
        for (int index = 0; index < signal.Length; index++)
        {
            sum += signal[index] * (double)signal[index];
        }

        return sum / signal.Length;
    }
}
