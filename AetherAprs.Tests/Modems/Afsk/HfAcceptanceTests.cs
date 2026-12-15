// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;
using AetherAprs.Tests.Modems;

using Xunit;

namespace AetherAprs.Tests.Modems.Afsk;

/// <summary>
/// The HF acceptance measurements (ADR-0015 Consequences, ADR-0029). They run on the defined
/// channel model, not on the air: 3 kHz of noise at a stated SNR, a carrier offset, a clock
/// error and optional two-tap fading. The numbers in the assertions are the bar the mode
/// must meet before it ships, not the number a run happened to reach.
/// </summary>
/// <remarks>
/// HF is measured at 300 baud on the 1600/1800 Hz pair with a ±40 Hz tuning window. The
/// wider ±60 Hz that ADR-0015 hoped for is not met by either detector on this channel, so the
/// documented tolerance is ±40 Hz (T-051); the operator's tuning indicator exists to get
/// inside it.
/// </remarks>
public sealed class HfAcceptanceTests
{
    private const int AudioSampleRateHz = 48000;
    private const double NoiseBandwidthHz = 3000.0;
    private const double MaximumCarrierOffsetHz = 40.0;
    private const double MaximumSampleRateError = 0.003;
    private const int BurstCount = 100;
    private const int FadingBurstCount = 100;

    private static readonly SampleRate AudioRate = SampleRate.FromDevice(AudioSampleRateHz);
    private static readonly Hertz Bandwidth = Hertz.From(NoiseBandwidthHz);
    private static readonly ModemProfile Hf = ModemProfiles.For(ModemMode.Hf300);
    private static readonly byte[] Payload = [.. SyntheticFrames.Alphanumeric];

    [Fact]
    public void ThreeHundredBaud_DecodesNinetyPercentAtTenDbWithDrift()
    {
        int decoded = DecodedBursts(snrDb: 10.0, FadingModel.None, BurstCount);

        Assert.True(decoded >= 90, $"Decoded {decoded} of {BurstCount} HF frames at 10 dB.");
    }

    [Fact]
    public void Fading_TwoTapModel_StillDecodesAboveEightyPercent()
    {
        int decoded = DecodedBursts(snrDb: 10.0, FadingModel.TwoTap, FadingBurstCount);

        Assert.True(decoded >= 80, $"Decoded {decoded} of {FadingBurstCount} faded HF frames at 10 dB.");
    }

    [Fact]
    public void NumericOffset_MatchesTheInjectedOffsetWithinTenHertz()
    {
        // The sign and the one-decimal readout are only useful if the number is the offset
        // the signal carries. The tracker needs a burst, not a frame, to settle — the same
        // way ADR-0004's Bell 202 measurement combines five frames — so each burst here is
        // five transmissions.
        const int BurstFrameCount = 5;
        int bursts = 50;
        Random random = new(20261208);
        double worst = 0.0;
        float[] frame = Modulate();
        float[] clean = new float[frame.Length * BurstFrameCount];
        for (int index = 0; index < BurstFrameCount; index++)
        {
            frame.CopyTo(clean, index * frame.Length);
        }

        for (int burst = 0; burst < bursts; burst++)
        {
            double offset = DrawOffset(random);
            ChannelModel channel = new(AudioRate, random.Next(), snrDb: 20.0, carrierOffset: FrequencyOffset.From(offset), bandwidth: Bandwidth);
            AfskDemodulator demodulator = new(AudioRate, Hf);
            demodulator.Process(channel.Apply(clean));
            demodulator.Flush();

            double error = Math.Abs(demodulator.EstimatedOffset.Value - offset);
            worst = Math.Max(worst, error);
            Assert.True(
                error <= 10.0,
                $"Burst {burst}: injected {offset:0.0} Hz, reported {demodulator.EstimatedOffset.Value:0.0} Hz.");
        }

        Assert.True(worst <= 10.0, $"Worst offset error was {worst:0.00} Hz over {bursts} bursts.");
    }

    private static int DecodedBursts(double snrDb, FadingModel fading, int count)
    {
        float[] clean = Modulate();
        Random random = new(20261209);
        int decoded = 0;
        for (int burst = 0; burst < count; burst++)
        {
            ChannelModel channel = new(
                AudioRate,
                random.Next(),
                snrDb,
                FrequencyOffset.From(DrawOffset(random)),
                DrawRateError(random),
                Bandwidth,
                fading);

            AfskDemodulator demodulator = new(AudioRate, Hf);
            List<byte[]> frames = [.. demodulator.Process(channel.Apply(clean)), .. demodulator.Flush()];
            if (frames.Exists(frame => frame.AsSpan().SequenceEqual(Payload)))
            {
                decoded++;
            }
        }

        return decoded;
    }

    private static float[] Modulate() => new AfskModulator(Hf).Modulate(HdlcFramer.Encode(Payload), AudioRate);

    private static double DrawOffset(Random random) =>
        ((random.NextDouble() * 2.0) - 1.0) * MaximumCarrierOffsetHz;

    private static double DrawRateError(Random random) =>
        ((random.NextDouble() * 2.0) - 1.0) * MaximumSampleRateError;
}
