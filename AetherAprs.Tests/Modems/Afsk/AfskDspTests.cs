// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;
using AetherAprs.Tests.Architecture;

using Xunit;

namespace AetherAprs.Tests.Modems.Afsk;

public class AfskDspTests
{
    // 48000 Hz gives an integer 40 samples per bit (48000 / 1200), so the
    // modulator and demodulator bit grids align exactly.
    private const int AudioSampleRateHz = 48000;

    private static readonly SampleRate AudioRate = SampleRate.FromDevice(AudioSampleRateHz);
    private static readonly ModemProfile Bell202 = ModemProfiles.For(ModemMode.Bell202_1200);
    private static readonly AfskModulator Modulator = new(Bell202);

    [Fact]
    public void Modulate_ThenDemodulate_RecoversFrame()
    {
        byte[] data = Encoding.ASCII.GetBytes("APRS TEST 123");
        byte[] bits = HdlcFramer.Encode(data);
        float[] samples = Modulator.Modulate(bits, AudioRate);

        AfskDemodulator demodulator = new(AudioRate, Bell202);
        List<byte[]> frames = [.. demodulator.Process(samples), .. demodulator.Flush()];

        Assert.Contains(frames, f => f.AsSpan().SequenceEqual(data));
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void Modulate_ThenDemodulate_RecoversFrameAtEveryProductionRate(int sampleRateHz)
    {
        // The device capture rate is 44100 Hz and the tests have only ever run at 48000;
        // the front end's filter coefficients and the delay it compensates both derive
        // from the sample rate, so both shipped rates are pinned here.
        SampleRate sampleRate = SampleRate.FromDevice(sampleRateHz);
        byte[] data = Encoding.ASCII.GetBytes("APRS TEST 123");
        byte[] bits = HdlcFramer.Encode(data);
        float[] samples = Modulator.Modulate(bits, sampleRate);

        AfskDemodulator demodulator = new(sampleRate, Bell202);
        List<byte[]> frames = [.. demodulator.Process(samples), .. demodulator.Flush()];

        Assert.Contains(frames, f => f.AsSpan().SequenceEqual(data));
    }

    [Fact]
    public void Modulate_ThenDemodulate_StuffedFrameRoundTrips()
    {
        byte[] data = [0xFF, 0x00, 0x7E, 0x55, 0xAA];
        byte[] bits = HdlcFramer.Encode(data);
        float[] samples = Modulator.Modulate(bits, AudioRate);

        AfskDemodulator demodulator = new(AudioRate, Bell202);
        List<byte[]> frames = [.. demodulator.Process(samples), .. demodulator.Flush()];

        Assert.Contains(frames, f => f.AsSpan().SequenceEqual(data));
    }

    [Fact]
    public void Modulate_EmptyBitStream_ReturnsEmptySamples() =>
        Assert.Empty(Modulator.Modulate([], AudioRate));

    [Fact]
    public void Modulate_InvalidAmplitude_Throws()
    {
        byte[] bits = HdlcFramer.Encode([0x01]);
        Assert.Throws<ArgumentOutOfRangeException>(() => Modulator.Modulate(bits, AudioRate, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Modulator.Modulate(bits, AudioRate, 1.5));
    }

    [Fact]
    public void ModulatingWithTheHistoricalProfile_ProducesTheHistoricalSamples()
    {
        // Captured from the modulator before the profile became its only input, so a
        // change to the NRZI mapping, the tone pair or the phase accumulator shows up
        // as a diff in the committed vector rather than a silently different signal.
        byte[] bits = [1, 0, 0, 1, 1, 0, 1, 0, 1, 1, 0, 0, 1, 1, 1, 0];
        string base64 = File.ReadAllText(Path.Combine(
            SourceScanner.FindRepositoryRoot(),
            "AetherAprs.Tests",
            "Modems",
            "Afsk",
            "Bell202GoldenVector.txt")).Trim();
        byte[] expectedBytes = Convert.FromBase64String(base64);
        float[] expected = new float[expectedBytes.Length / sizeof(float)];
        Buffer.BlockCopy(expectedBytes, 0, expected, 0, expectedBytes.Length);

        float[] actual = Modulator.Modulate(bits, AudioRate);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Demodulator_Reset_ClearsState()
    {
        byte[] data = Encoding.ASCII.GetBytes("HELLO");
        byte[] bits = HdlcFramer.Encode(data);
        float[] samples = Modulator.Modulate(bits, AudioRate);

        AfskDemodulator demodulator = new(AudioRate, Bell202);
        demodulator.Process(samples);
        demodulator.Reset();

        // After reset, a fresh demodulation still recovers the frame.
        List<byte[]> frames = [.. demodulator.Process(samples), .. demodulator.Flush()];

        Assert.Contains(frames, f => f.AsSpan().SequenceEqual(data));
    }
}
