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
}
