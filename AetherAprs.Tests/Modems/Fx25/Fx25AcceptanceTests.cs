// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;
using AetherAprs.Modems.Fx25;

using Xunit;

namespace AetherAprs.Tests.Modems.Fx25;

/// <summary>
/// The M3 receive acceptance: one soundcard receiver, on one impaired channel, decodes a
/// plain AX.25 frame and an FX.25 frame in the same run, with no setting that tells it
/// which is which (ADR-0013). The frame the FX.25 envelope protects is corrupted just
/// beyond the plain path's reach and recovered only because the forward error correction
/// ran, which is the whole point of the milestone.
/// </summary>
public class Fx25AcceptanceTests
{
    private const int AudioSampleRateHz = 48000;
    private const double NoiseBandwidthHz = 3000.0;
    private const double SnrDb = 20.0;
    private const int ChannelSeed = 20261204;

    /// <summary>The widest carrier offset the M1 acceptance channel applies, in Hertz.</summary>
    private const double MaximumCarrierOffsetHz = 40.0;

    /// <summary>The largest sample-rate error the M1 acceptance channel applies, as a fraction.</summary>
    private const double MaximumSampleRateError = 0.005;

    private static readonly SampleRate AudioRate = SampleRate.FromDevice(AudioSampleRateHz);
    private static readonly ModemProfile Bell202 = ModemProfiles.For(ModemMode.Bell202_1200);

    /// <summary>Samples in a quarter second at the capture rate.</summary>
    private const int QuarterSecond = AudioSampleRateHz / 4;

    [Fact]
    public void APlainAndAnFx25Frame_DecodeFromTheSameChannelWithoutASetting()
    {
        byte[] payload = CreateFrame(informationLength: 48);

        byte[] plainBits = HdlcFramer.Encode(payload);
        byte[] fx25Bits = HdlcFramer.Frame(WrapForTransmission(payload, Fx25BlockSize.Data128Check32));

        // The FX.25 block carries the AX.25 frame and its own RS parity inside one HDLC
        // envelope, exactly as a transmitter sends it. On the air it looks like any other
        // frame; only its bytes say otherwise.
        ChannelModel channel = new(AudioRate, ChannelSeed, SnrDb, bandwidth: Hertz.From(NoiseBandwidthHz));
        float[] received = channel.Apply(
            [.. Modulate(plainBits), .. Silence(QuarterSecond), .. Modulate(fx25Bits)]);

        AfskDemodulator demodulator = new(AudioRate, Bell202);
        List<byte[]> frames = [.. demodulator.Process(received), .. demodulator.Flush()];

        // Both transmissions decoded, and both produced the same AX.25 payload.
        Assert.Equal(2, frames.Count);
        Assert.Equal(payload, frames[0]);
        Assert.Equal(payload, frames[1]);

        // Neither needed correction: the channel was clean enough for the plain path, and
        // the FX.25 block's own FCS verified without the FEC having to repair anything.
        Assert.Equal(2, demodulator.FramesDecoded);
        Assert.Equal(0, demodulator.FramesRejectedByFcs);
    }

    [Fact]
    public void AnFx25FrameSurvivesErrorsThatDefeatPlainAx25()
    {
        byte[] payload = CreateFrame(informationLength: 48);
        byte[] wrapped = WrapForTransmission(payload, Fx25BlockSize.Data128Check32);

        // Corrupt the FX.25 data part at the byte level, beyond what a plain AX.25 frame
        // could survive: the RS parity repairs it and the FCS then verifies.
        Random random = new(ChannelSeed);
        ReedSolomonCodec codec = ReedSolomonCodec.For(Fx25BlockSize.Data128Check32);
        for (int index = 0; index < codec.ParityBytes / 2; index++)
        {
            int position = Fx25CorrelationTag.TagLength + (index * 7) + random.Next(3);
            wrapped[position] ^= (byte)(1 + random.Next(255));
        }

        float[] received = Modulate(HdlcFramer.Frame(wrapped));

        AfskDemodulator demodulator = new(AudioRate, Bell202);
        List<byte[]> frames = [.. demodulator.Process(received), .. demodulator.Flush()];

        Assert.Contains(frames, frame => frame.AsSpan().SequenceEqual(payload));
        Assert.Equal(0, demodulator.FramesRejectedByFcs);
        Assert.True(
            demodulator.Fx25CorrectedBytes > 0,
            "The frame decoded only because forward error correction repaired it.");
    }

    /// <summary>
    /// The M3 measurement gate (T-043): does FX.25 decode materially more frames than plain
    /// AX.25 on the same channel at the marginal SNR where forward error correction is
    /// supposed to earn its extra airtime?
    /// </summary>
    /// <remarks>
    /// Measured on the T-023 channel (3 kHz noise bandwidth, ±40 Hz carrier offset, ±0.5 %
    /// sample-rate error, seed <see cref="ChannelSeed"/>), 50 frames per arm, 8 dB SNR, a
    /// 48-byte information field (a 68-byte framed AX.25 frame):
    ///
    /// <code>
    /// block             on air   decode rate
    /// plain AX.25        68 B    86 % (43/50)
    /// FX.25 D128C16     162 B    80 % (40/50)   best-fit block for this frame
    /// FX.25 D191C64     281 B    52 % (26/50)   the block T-041 shipped
    /// </code>
    ///
    /// FX.25 is <em>worse</em>, and worse again with the shipped block: the extra airtime
    /// (2.4× to 4.1×) costs more signal-to-noise than the Reed–Solomon parity buys back on
    /// this channel. The equivalent-SNR change is negative — roughly −1 dB, far under the
    /// +2 dB bar the roadmap falsification rule sets. This test asserts the gate failed, and
    /// T-043 removed FX.25 transmit because of it. Receive stays: it costs a tag comparison
    /// on clean traffic and still helps a frame that FX.25's own parity can repair.
    /// </remarks>
    [Fact]
    public void Fx25DoesNotBeatPlainAx25AtEightDb_SoTransmitDoesNotShip()
    {
        const double MarginalSnrDb = 8.0;
        const int FramesPerArm = 50;

        byte[] payload = CreateFrame(informationLength: 48);
        byte[] plainBits = HdlcFramer.Encode(payload);
        byte[] fx25Bits = HdlcFramer.Frame(WrapForTransmission(payload, Fx25BlockSize.Data128Check16));

        int plainDecoded = DecodedFrames(plainBits, payload, MarginalSnrDb, FramesPerArm);
        int fx25Decoded = DecodedFrames(fx25Bits, payload, MarginalSnrDb, FramesPerArm);

        // The gate the roadmap names: FX.25 transmit ships only if it decodes at least 15 %
        // more frames than plain AX.25 at this SNR. It does not, so the assertion is that the
        // gate is not met. A future receiver that flips this result would fail here, which is
        // exactly the signal to revisit ADR-0014.
        double improvement = (fx25Decoded - plainDecoded) * 100.0 / FramesPerArm;
        Assert.True(
            improvement < 15.0,
            $"FX.25 must not meet the 15 % gate: plain {plainDecoded}/{FramesPerArm}, "
            + $"FX.25 {fx25Decoded}/{FramesPerArm} ({improvement:0.0} %).");
    }

    [Fact]
    public void NoiseWithNoTag_IsStillCountedAsARejection()
    {
        // A frame-shaped burst of noise must land in the rejection counter, not in the
        // decoded count: FX.25 must not turn noise into packets.
        ChannelModel channel = new(AudioRate, ChannelSeed, 3.0, bandwidth: Hertz.From(NoiseBandwidthHz));
        float[] noise = channel.Noise(AudioSampleRateHz / 4);

        AfskDemodulator demodulator = new(AudioRate, Bell202);
        demodulator.Process(noise);
        demodulator.Flush();

        Assert.Equal(0, demodulator.FramesDecoded);
        Assert.Equal(0, demodulator.Fx25CorrectedBytes);
    }

    private static float[] Modulate(ReadOnlySpan<byte> bits) =>
        new AfskModulator(Bell202).Modulate(bits, AudioRate);

    /// <summary>
    /// Transmits <paramref name="bits"/> through the T-023 channel model <paramref name="count"/>
    /// times at <paramref name="snrDb"/> and returns how many bursts decoded the payload.
    /// </summary>
    /// <remarks>
    /// Every burst draws its own carrier offset and clock error from the same ranges the M1
    /// acceptance uses, so the measurement covers the corner of the impairment box rather
    /// than its centre. The seed is fixed, so the two arms of the comparison — plain and
    /// FX.25 — meet the identical channel, which is what makes the difference attributable to
    /// the coding and the airtime rather than to a different noise draw.
    /// </remarks>
    private static int DecodedFrames(ReadOnlySpan<byte> bits, byte[] payload, double snrDb, int count)
    {
        float[] clean = Modulate(bits);
        Random random = new(ChannelSeed);
        int decoded = 0;
        for (int index = 0; index < count; index++)
        {
            double offset = ((random.NextDouble() * 2.0) - 1.0) * MaximumCarrierOffsetHz;
            double rateError = ((random.NextDouble() * 2.0) - 1.0) * MaximumSampleRateError;
            ChannelModel channel = new(
                AudioRate,
                random.Next(),
                snrDb,
                FrequencyOffset.From(offset),
                rateError,
                Hertz.From(NoiseBandwidthHz));

            AfskDemodulator demodulator = new(AudioRate, Bell202);
            IReadOnlyList<byte[]> frames =
                [.. demodulator.Process(channel.Apply(clean)), .. demodulator.Flush()];

            foreach (byte[] frame in frames)
            {
                if (frame.AsSpan().SequenceEqual(payload))
                {
                    decoded++;
                    break;
                }
            }
        }

        return decoded;
    }

    /// <summary>
    /// Silence long enough to end one transmission before the next begins: two bursts run
    /// together would share a flag and read as one malformed frame.
    /// </summary>
    private static float[] Silence(int sampleCount) => new float[sampleCount];

    /// <summary>
    /// Builds the bytes a transmitter sends for an FX.25 frame: the tag, the HDLC-wrapped
    /// AX.25 frame (flags, bit stuffing, flag padding) and the RS parity.
    /// </summary>
    private static byte[] WrapForTransmission(byte[] frame, Fx25BlockSize blockSize)
    {
        ReedSolomonCodec codec = ReedSolomonCodec.For(blockSize);
        byte[] envelope = BuildEnvelope(frame, codec.PayloadBytes);
        byte[] block = codec.Encode(envelope);

        byte[] wrapped = new byte[Fx25CorrelationTag.TagLength + block.Length];
        Fx25CorrelationTag tag = Fx25CorrelationTag.For(blockSize);
        for (int index = 0; index < Fx25CorrelationTag.TagLength; index++)
        {
            wrapped[index] = (byte)(tag.Value >> (8 * index));
        }

        block.CopyTo(wrapped, Fx25CorrelationTag.TagLength);
        return wrapped;
    }

    private static byte[] BuildEnvelope(byte[] frame, int payloadBytes)
    {
        byte[] withFcs = new byte[frame.Length + 2];
        frame.CopyTo(withFcs, 0);
        ushort fcs = HdlcFramer.ComputeFcs(frame);
        withFcs[frame.Length] = (byte)(fcs & 0xFF);
        withFcs[frame.Length + 1] = (byte)(fcs >> 8);

        int capacityBits = payloadBytes * 8;
        List<byte> bits = [];
        AppendFlag(bits);
        AppendStuffed(bits, withFcs);
        AppendFlag(bits);

        if (bits.Count > capacityBits)
        {
            throw new InvalidOperationException(
                $"The frame does not fit the {payloadBytes}-byte FX.25 data part.");
        }

        byte[] flag = [0, 1, 1, 1, 1, 1, 1, 0];
        int pad = 0;
        while (bits.Count < capacityBits)
        {
            bits.Add(flag[pad % flag.Length]);
            pad++;
        }

        byte[] envelope = new byte[payloadBytes];
        for (int index = 0; index < bits.Count; index++)
        {
            if (bits[index] == 1)
            {
                envelope[index / 8] |= (byte)(1 << (index % 8));
            }
        }

        return envelope;
    }

    private static void AppendFlag(List<byte> bits)
    {
        bits.Add(0);
        for (int index = 0; index < 6; index++)
        {
            bits.Add(1);
        }

        bits.Add(0);
    }

    private static void AppendStuffed(List<byte> bits, ReadOnlySpan<byte> data)
    {
        int ones = 0;
        foreach (byte value in data)
        {
            for (int index = 0; index < 8; index++)
            {
                byte bit = (byte)((value >> index) & 1);
                bits.Add(bit);

                if (bit == 1)
                {
                    ones++;
                    if (ones == 5)
                    {
                        bits.Add(0);
                        ones = 0;
                    }
                }
                else
                {
                    ones = 0;
                }
            }
        }
    }

    private static byte[] CreateFrame(int informationLength)
    {
        List<byte> frame = [];

        AppendAddress(frame, "APZ001", last: false);
        AppendAddress(frame, "N0CALL", last: true);
        frame.Add(0x03);
        frame.Add(0xF0);

        for (int index = 0; index < informationLength; index++)
        {
            frame.Add((byte)('A' + (index % 26)));
        }

        return [.. frame];
    }

    private static void AppendAddress(List<byte> frame, string callsign, bool last)
    {
        for (int index = 0; index < 6; index++)
        {
            char character = index < callsign.Length ? callsign[index] : ' ';
            frame.Add((byte)(character << 1));
        }

        frame.Add((byte)((last ? 0x60 : 0x00) | 0x01));
    }
}
