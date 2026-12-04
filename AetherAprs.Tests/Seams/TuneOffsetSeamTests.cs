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

namespace AetherAprs.Tests.Seams;

/// <summary>
/// The operator's tuning shift is one value that moves both tones on receive and transmit
/// (ADR-0004, ADR-0015). These tests pin the seam: the modulator and the demodulator must
/// see the same shifted pair, and the shift must move the mark and the space equally, so a
/// station the operator tuned onto decodes bit-for-bit.
/// </summary>
public sealed class TuneOffsetSeamTests
{
    private const int AudioSampleRateHz = 48000;

    private static readonly SampleRate AudioRate = SampleRate.FromDevice(AudioSampleRateHz);
    private static readonly byte[] Payload = [.. SyntheticFrames.Alphanumeric];

    [Fact]
    public void TransmitAndReceiveUseTheSameTonePair()
    {
        // One profile, shifted once, fed to both ends: at zero residual the locally
        // transmitted frame decodes bit-identically.
        ModemProfile profile = ModemProfiles.For(ModemMode.Hf300);

        AfskModulator modulator = new(profile);
        float[] samples = modulator.Modulate(HdlcFramer.Encode(Payload), AudioRate);

        AfskDemodulator demodulator = new(AudioRate, profile);
        List<byte[]> frames = [.. demodulator.Process(samples), .. demodulator.Flush()];

        Assert.Contains(frames, frame => frame.AsSpan().SequenceEqual(Payload));
    }

    [Fact]
    public void AManualOffset_MovesBothTonesEqually()
    {
        // Assert on the modulator's output frequency content, not on a field: the mark and
        // the space must each move by the same number of hertz.
        ModemProfile nominal = ModemProfiles.For(ModemMode.Hf300);
        Hertz shift = Hertz.From(35.0);
        ModemProfile tuned = nominal.WithTuneOffset(shift);

        double nominalMark = DominantFrequency(nominal, mark: true);
        double nominalSpace = DominantFrequency(nominal, mark: false);
        double tunedMark = DominantFrequency(tuned, mark: true);
        double tunedSpace = DominantFrequency(tuned, mark: false);

        Assert.Equal(nominal.MarkFrequency.Value + shift.Value, tunedMark, 2);
        Assert.Equal(nominal.SpaceFrequency.Value + shift.Value, tunedSpace, 2);
        Assert.Equal(tunedMark - nominalMark, tunedSpace - nominalSpace, 1);
    }

    /// <summary>
    /// Modulates a long run of one tone through the profile and returns the frequency the
    /// output energy peaks at, so the assertion is on the signal the radio would emit.
    /// </summary>
    private static double DominantFrequency(ModemProfile profile, bool mark)
    {
        // A run of the same tone: bit 0 toggles to space after the initial mark, so a
        // leading 1 keeps mark and a leading 0 then all-1s holds space.
        byte[] bits = new byte[256];
        if (!mark)
        {
            bits[0] = 0;
        }

        for (int index = mark ? 0 : 1; index < bits.Length; index++)
        {
            bits[index] = 1;
        }

        float[] samples = new AfskModulator(profile).Modulate(bits, AudioRate);

        double expectedNominal = mark ? profile.MarkFrequency.Value : profile.SpaceFrequency.Value;
        double bestFrequency = expectedNominal;
        double bestPower = double.NegativeInfinity;
        for (double frequency = expectedNominal - 40.0; frequency <= expectedNominal + 40.0; frequency += 0.25)
        {
            double power = PowerAt(samples, frequency);
            if (power > bestPower)
            {
                bestPower = power;
                bestFrequency = frequency;
            }
        }

        return bestFrequency;
    }

    private static double PowerAt(float[] samples, double frequency)
    {
        // Skip the modulator's leading silence and phase-in transient.
        int start = samples.Length / 4;
        double increment = 2.0 * Math.PI * frequency / AudioSampleRateHz;
        double inPhase = 0.0;
        double quadrature = 0.0;
        for (int index = start; index < samples.Length; index++)
        {
            double window = 0.5 - (0.5 * Math.Cos(2.0 * Math.PI * (index - start) / (samples.Length - start)));
            inPhase += samples[index] * window * Math.Cos(increment * index);
            quadrature += samples[index] * window * Math.Sin(increment * index);
        }

        return (inPhase * inPhase) + (quadrature * quadrature);
    }
}
