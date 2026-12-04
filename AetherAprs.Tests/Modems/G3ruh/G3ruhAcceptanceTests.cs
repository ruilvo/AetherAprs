// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;
using AetherAprs.Modems.G3ruh;

using Xunit;

namespace AetherAprs.Tests.Modems.G3ruh;

/// <summary>
/// The M5 acceptance measurements (ADR-0018, ADR-0029). They run on the defined channel model,
/// not on the air: additive noise at a stated SNR on a baseband path. The numbers in the
/// assertions are the bar the mode must meet before it ships, not the number a run happened to
/// reach.
/// </summary>
public sealed class G3ruhAcceptanceTests
{
    private const double SnrDb = 15.0;
    private const int BurstCount = 200;
    private const int AudioSampleRateHz = 48000;
    private const int ProductionSampleRateHz = 44100;

    private static readonly byte[] Payload = [.. SyntheticFrames.Beacon];

    [Fact]
    public void LoopbackAtFortyFourOneHundred_DecodesNinetyFivePercentAtFifteenDb() =>
        AssertDecodesNinetyFivePercent(ProductionSampleRateHz);

    [Fact]
    public void LoopbackAtFortyEightThousand_DecodesNinetyFivePercentAtFifteenDb() =>
        AssertDecodesNinetyFivePercent(AudioSampleRateHz);

    [Fact]
    public void AThreeToThreeThousandHertzVoicePath_FailsVisibly()
    {
        // A phone speaker/microphone path carries roughly 300-3000 Hz, which cannot hold the
        // 9600-baud baseband signal. The mode must fail visibly: almost every frame lost, no
        // false frame passing its FCS, and the statistics reporting low confidence rather than
        // silence (ADR-0019, T-060).
        const int SampleRateHz = 44100;
        SampleRate rate = SampleRate.FromDevice(SampleRateHz);
        ModemProfile profile = ModemProfiles.For(ModemMode.G3Ruh_9600);
        float[] clean = ModulateFrame(rate);
        float[] bandLimited = VoiceBandFilter.Apply(clean, rate);
        Random random = new(20261216);

        int decoded = 0;
        int falseFramesWithValidFcs = 0;
        double confidenceSum = 0.0;
        const int Bursts = 50;
        for (int burst = 0; burst < Bursts; burst++)
        {
            ChannelModel channel = new(rate, random.Next(), SnrDb, FrequencyOffset.Zero, 0.0, Hertz.From(SampleRateHz));
            BasebandFskDemodulator demodulator = new(rate, profile);
            List<byte[]> frames = [.. demodulator.Process(channel.Apply(bandLimited)), .. demodulator.Flush()];

            // The demodulator only returns frames whose FCS verified, so anything returned is a
            // frame the receiver wrongly believed.
            if (frames.Exists(frame => frame.AsSpan().SequenceEqual(Payload)))
            {
                decoded++;
            }

            falseFramesWithValidFcs += frames.Count;
            confidenceSum += demodulator.SymbolConfidence;
        }

        double frameErrorRate = 1.0 - ((double)decoded / Bursts);
        double meanConfidence = confidenceSum / Bursts;

        Assert.True(frameErrorRate > 0.9, $"Frame error rate {frameErrorRate:P0} was not above 90%.");
        Assert.Equal(0, falseFramesWithValidFcs);
        Assert.True(meanConfidence < 0.6, $"Mean confidence {meanConfidence:0.00} was not low on a voice path.");
    }

    [Fact]
    public void TenMegabytesOfScrambledData_RoundTripIsBitExact()
    {
        // The scrambler criterion, end to end: ten mebibytes of seeded pseudo-random bits,
        // scrambled and then descrambled, must be bit-exact. It is chunked so the test does not
        // allocate the whole volume at once.
        const long TotalBits = 10L * 1024 * 1024 * 8;
        const int ChunkBits = 64 * 1024;

        G3RuhScrambler scrambler = new();
        G3RuhDescrambler descrambler = new();
        Random random = new(20261214);
        byte[] source = new byte[ChunkBits];

        long processed = 0;
        while (processed < TotalBits)
        {
            int count = (int)Math.Min(ChunkBits, TotalBits - processed);
            for (int index = 0; index < count; index++)
            {
                source[index] = (byte)random.Next(2);
            }

            for (int index = 0; index < count; index++)
            {
                byte scrambled = scrambler.Scramble(source[index]);
                Assert.Equal(source[index], descrambler.Descramble(scrambled));
            }

            processed += count;
        }

        Assert.Equal(TotalBits, processed);
    }

    private static void AssertDecodesNinetyFivePercent(int sampleRateHz)
    {
        SampleRate rate = SampleRate.FromDevice(sampleRateHz);
        ModemProfile profile = ModemProfiles.For(ModemMode.G3Ruh_9600);
        float[] clean = ModulateFrame(rate);
        Random random = new(20261215);

        int decoded = 0;
        for (int burst = 0; burst < BurstCount; burst++)
        {
            // A baseband channel with additive noise at the stated SNR; no carrier offset (the
            // mode is baseband) and a small sample-clock error to exercise the timing loop.
            ChannelModel channel = new(
                rate,
                random.Next(),
                SnrDb,
                FrequencyOffset.Zero,
                sampleRateError: ((random.NextDouble() * 2.0) - 1.0) * 0.002,
                Hertz.From(sampleRateHz));

            BasebandFskDemodulator demodulator = new(rate, profile);
            List<byte[]> frames = [.. demodulator.Process(channel.Apply(clean)), .. demodulator.Flush()];
            if (frames.Exists(frame => frame.AsSpan().SequenceEqual(Payload)))
            {
                decoded++;
            }
        }

        Assert.True(
            decoded >= 190,
            $"Decoded {decoded} of {BurstCount} G3RUH frames at {sampleRateHz} Hz and {SnrDb} dB.");
    }

    private static float[] ModulateFrame(SampleRate rate)
    {
        byte[] bits = HdlcFramer.Encode(Payload);
        float[] signal = new BasebandFskModulator(ModemProfiles.For(ModemMode.G3Ruh_9600)).Modulate(bits, rate);

        // A live capture carries silence after the burst; the trailing quarter second lets the
        // delay line carry the last bits to their eye before the capture is closed.
        float[] trailingSilence = new float[rate.Value / 4];
        return [.. signal, .. trailingSilence];
    }

    /// <summary>
    /// A 300–3000 Hz band-pass, the pass band a phone speaker/microphone path provides. It is a
    /// cascade of second-order band-pass sections (RBJ constant-0-dB-peak-gain), which is close
    /// enough to a real voice path to prove the mode cannot survive one.
    /// </summary>
    private static class VoiceBandFilter
    {
        private const double LowHz = 300.0;
        private const double HighHz = 3000.0;
        private const int Sections = 4;

        public static float[] Apply(ReadOnlySpan<float> input, SampleRate sampleRate)
        {
            double centre = Math.Sqrt(LowHz * HighHz);
            double bandwidth = HighHz - LowHz;
            double omega = 2.0 * Math.PI * centre / sampleRate.Value;
            double q = centre / bandwidth;
            double alpha = Math.Sin(omega) / (2.0 * q);
            double a0 = 1.0 + alpha;

            double b0 = alpha / a0;
            double b2 = -alpha / a0;
            double a1 = -2.0 * Math.Cos(omega) / a0;
            double a2 = (1.0 - alpha) / a0;

            double[] state1 = new double[Sections];
            double[] state2 = new double[Sections];
            float[] output = new float[input.Length];
            for (int index = 0; index < input.Length; index++)
            {
                double value = input[index];
                for (int section = 0; section < Sections; section++)
                {
                    double filtered = (b0 * value) + state1[section];
                    state1[section] = (-(a1 * filtered)) + state2[section];
                    state2[section] = (b2 * value) - (a2 * filtered);
                    value = filtered;
                }

                output[index] = (float)value;
            }

            return output;
        }
    }
}
