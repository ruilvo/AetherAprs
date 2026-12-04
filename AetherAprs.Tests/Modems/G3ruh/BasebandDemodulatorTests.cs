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
/// The baseband demodulator recovers the bit stream the baseband modulator produced: a
/// matched filter, then a frequency discriminator, then the shared symbol-timing loop, then
/// NRZI and descrambling, feeding the same HDLC deframer AFSK uses (ADR-0018).
/// </summary>
public sealed class BasebandDemodulatorTests
{
    private const int ProductionRateHz = 44100;

    private static readonly ModemProfile G3Ruh = ModemProfiles.For(ModemMode.G3Ruh_9600);

    private static readonly byte[] Payload = [.. SyntheticFrames.Alphanumeric];

    [Fact]
    public void LoopbackAtFortyEightThousand_DecodesCleanly() =>
        AssertDecodesCleanly(48000);

    [Fact]
    public void LoopbackAtFortyFourOneHundred_DecodesCleanly() =>
        AssertDecodesCleanly(ProductionRateHz);

    [Fact]
    public void WhiteNoise_ProducesLowConfidenceDecisions()
    {
        SampleRate rate = SampleRate.FromDevice(48000);

        // A clean frame drives the slicer's confidence high.
        BasebandFskDemodulator cleanReceiver = new(rate, G3Ruh);
        cleanReceiver.Process(ModulateFrame(rate));
        cleanReceiver.Flush();
        double cleanConfidence = cleanReceiver.SymbolConfidence;

        // Noise alone produces decisions the slicer is far less sure of. The assertion is the
        // separation between the two, which is what the diagnostics page renders: a narrow path
        // shows low confidence, not silence.
        Random random = new(20261208);
        BasebandFskDemodulator noiseReceiver = new(rate, G3Ruh);
        float[] noise = new float[rate.Value / 5];
        for (int index = 0; index < noise.Length; index++)
        {
            noise[index] = (float)((random.NextDouble() * 2.0) - 1.0);
        }

        noiseReceiver.Process(noise);
        noiseReceiver.Flush();

        Assert.True(
            noiseReceiver.SymbolConfidence < cleanConfidence - 0.15,
            $"Noise confidence {noiseReceiver.SymbolConfidence:0.00} was not clearly below the "
                + $"clean frame's {cleanConfidence:0.00}.");
    }

    private static void AssertDecodesCleanly(int sampleRateHz)
    {
        SampleRate rate = SampleRate.FromDevice(sampleRateHz);
        float[] clean = ModulateFrame(rate);

        BasebandFskDemodulator demodulator = new(rate, G3Ruh);
        List<byte[]> frames = [.. demodulator.Process(clean), .. demodulator.Flush()];

        Assert.True(
            frames.Exists(frame => frame.AsSpan().SequenceEqual(Payload)),
            $"No frame decoded at {sampleRateHz} Hz loopback.");
    }

    private static float[] ModulateFrame(SampleRate rate)
    {
        byte[] bits = HdlcFramer.Encode(Payload);
        float[] signal = new BasebandFskModulator(G3Ruh).Modulate(bits, rate);

        // The matched filter and discriminator delay the signal; the trailing silence lets
        // the last bits finish. A quarter second is several frames' worth of margin.
        float[] trailingSilence = new float[rate.Value / 4];
        return [.. signal, .. trailingSilence];
    }
}
