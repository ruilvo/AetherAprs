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
/// The frequency-discriminator detector and the profile-driven selection that routes a
/// mode to it (ADR-0015). The case the correlator cannot do is the one that matters:
/// separating 300 baud tones that are only 200 Hz apart, where a one-bit tone pair is not
/// orthogonal.
/// </summary>
public class DiscriminatorDetectorTests
{
    private const int AudioSampleRateHz = 48000;

    private static readonly SampleRate AudioRate = SampleRate.FromDevice(AudioSampleRateHz);
    private static readonly ModemProfile Hf = ModemProfiles.For(ModemMode.Hf300);

    [Fact]
    public void TheTwoHfTones_AreSeparatedAtThreeHundredBaud()
    {
        // A frame over the HF tone pair must round-trip through the discriminator on a clean
        // signal, which is the case a per-bit correlator cannot do at h ≈ 0.67. The
        // discriminator is not the catalog's HF detector (T-051), but its eye is correct on a
        // clean channel; the noise-limited limitation is recorded in ADR-0015.
        ModemProfile discriminator = new(
            ModemMode.Hf300,
            BaudRate.From(300),
            Hertz.From(1600.0),
            Hertz.From(1800.0),
            Hertz.Zero,
            scrambled: false,
            DetectorKind.Discriminator,
            SampleRate.FromDevice(8000));

        byte[] payload = [.. SyntheticFrames.Alphanumeric];
        float[] samples = new AfskModulator(discriminator).Modulate(HdlcFramer.Encode(payload), AudioRate);

        AfskDemodulator demodulator = new(AudioRate, discriminator);
        List<byte[]> frames = [.. demodulator.Process(samples), .. demodulator.Flush()];

        Assert.Contains(frames, frame => frame.AsSpan().SequenceEqual(payload));
    }

    [Theory]
    [InlineData(1600.0, true)]
    [InlineData(1800.0, false)]
    public void AToneAtEitherFrequency_IsDecidedByTheDiscriminator(double frequency, bool expectsMark)
    {
        DiscriminatorDetector detector = new(Hf, AudioRate);
        BandPassFilter filter = new(Hf, AudioRate);

        float soft = 0f;
        for (int index = 0; index < AudioSampleRateHz / 2; index++)
        {
            double phase = 2.0 * Math.PI * frequency * index / AudioSampleRateHz;
            (soft, _) = detector.Detect(filter.Process((float)(0.5 * Math.Sin(phase))));
        }

        Assert.True(
            expectsMark ? soft > 0.5f : soft < -0.5f,
            $"A {frequency} Hz tone produced a soft value of {soft}.");
    }

    [Fact]
    public void WhiteNoise_ProducesNoDecisionsAboveThreshold()
    {
        // Noise must not be mistaken for a tone: its instantaneous frequency jitters, so the
        // detector's confidence stays low on average, and the decoder never completes a
        // frame. The severe case is noise at full amplitude with no signal at all.
        ChannelModel channel = new(AudioRate, seed: 20261204, snrDb: 0.0);
        DiscriminatorDetector detector = new(Hf, AudioRate);
        BandPassFilter filter = new(Hf, AudioRate);

        int windows = 0;
        double confidenceSum = 0.0;
        foreach (float sample in channel.Noise(200_000))
        {
            (_, float confidence) = detector.Detect(filter.Process(sample));
            confidenceSum += confidence;
            windows++;
        }

        Assert.True(
            confidenceSum / windows < 0.3,
            $"Noise windows averaged {confidenceSum / windows:0.000} confidence.");

        // The end-to-end guarantee: noise alone never produces a frame with a valid FCS.
        AfskDemodulator demodulator = new(AudioRate, Hf);
        List<byte[]> frames =
            [.. demodulator.Process(channel.Noise(400_000)), .. demodulator.Flush()];

        Assert.Empty(frames);
    }

    [Fact]
    public void EveryDetectorKind_IsReachable()
    {
        // The selection is an exhaustive switch over DetectorKind, so every member names a
        // detector the demodulator builds. Bypass the catalog's own rows to prove each kind
        // is reachable through a profile, not merely present in an enum.
        foreach (DetectorKind kind in Enum.GetValues<DetectorKind>())
        {
            ModemProfile profile = new(
                ModemMode.Hf300,
                BaudRate.From(300),
                Hertz.From(1600.0),
                Hertz.From(1800.0),
                Hertz.Zero,
                scrambled: false,
                kind,
                SampleRate.FromDevice(8000));

            // Building the demodulator runs the switch; a member with no detector throws.
            AfskDemodulator demodulator = new(AudioRate, profile);
            demodulator.Process([0.0f, 0.0f, 0.0f, 0.0f]);
        }

        // The enum itself is part of the persisted contract: a new member fails here rather
        // than silently reinterpreting a stored profile value.
        Assert.Equal(1, (int)DetectorKind.Correlator);
        Assert.Equal(2, (int)DetectorKind.Discriminator);
    }
}
