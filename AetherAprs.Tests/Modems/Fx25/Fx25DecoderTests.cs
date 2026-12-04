// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Modems.Afsk;
using AetherAprs.Modems.Fx25;

using Xunit;

namespace AetherAprs.Tests.Modems.Fx25;

public class Fx25DecoderTests
{
    private const int Seed = 20261204;

    private static readonly Fx25BlockSize[] WrappableSizes =
    [
        Fx25BlockSize.Data128Check32,
        Fx25BlockSize.Data191Check64,
    ];

    /// <summary>The 0x7E flag, least-significant bit first, used to pad a data part.</summary>
    private static readonly byte[] FlagPattern = [0, 1, 1, 1, 1, 1, 1, 0];

    [Fact]
    public void APlainFrame_IsPassedThroughUnchanged()
    {
        // A plain AX.25 frame is not FX.25 at all: TryUnwrap must decline it so the caller
        // keeps the frame it already validated, rather than inventing a payload.
        byte[] frame = CreateFrame();

        Assert.False(Fx25Decoder.TryUnwrap(frame, out ReadOnlySpan<byte> payload, out int correctedBytes));
        Assert.True(payload.IsEmpty);
        Assert.Equal(0, correctedBytes);
    }

    [Fact]
    public void ACorruptedPlainFrame_IsNotMisreadAsFx25()
    {
        // A frame whose FCS failed and whose first bytes match no tag must be a rejection,
        // never a wrong payload. This is the case a receiver meets on every burst of noise.
        byte[] frame = CreateFrame();
        frame[^1] ^= 0xFF;

        Assert.False(Fx25Decoder.TryUnwrap(frame, out ReadOnlySpan<byte> payload, out int correctedBytes));
        Assert.True(payload.IsEmpty);
        Assert.Equal(0, correctedBytes);
    }

    [Fact]
    public void AnUnknownTag_IsTreatedAsPlain()
    {
        // Reserved and undefined tags are not FX.25. They must be handed back untouched so
        // the plain AX.25 path can still decide about them.
        byte[] data = new byte[64];
        new Random(Seed).NextBytes(data);
        data[0] = 0x00;
        data[1] = 0x11;
        data[2] = 0x22;

        Assert.False(Fx25Decoder.TryUnwrap(data, out _, out _));
    }

    [Fact]
    public void ACorrectedFrame_IncrementsTheCorrectedCount()
    {
        Random random = new(Seed);

        foreach (Fx25BlockSize blockSize in WrappableSizes)
        {
            byte[] frame = CreateFrame(40 + random.Next(20));
            byte[] wrapped = Wrap(frame, blockSize, out ReedSolomonCodec codec);

            // Corrupt bytes inside the RS-protected region, staying within the correctable
            // limit so the test asserts a repair rather than a refusal.
            int errorCount = codec.ParityBytes / 2;
            int[] positions = DistinctPositions(random, codec.PayloadBytes, errorCount);
            for (int index = 0; index < positions.Length; index++)
            {
                int position = Fx25CorrelationTag.TagLength + positions[index];
                wrapped[position] ^= (byte)(1 + random.Next(255));
            }

            Assert.True(Fx25Decoder.TryUnwrap(wrapped, out ReadOnlySpan<byte> payload, out int correctedBytes));

            Assert.Equal(errorCount, correctedBytes);
            Assert.Equal(frame, payload.ToArray());
        }
    }

    [Fact]
    public void ACleanWrappedFrame_DecodesWithNoCorrections()
    {
        byte[] frame = CreateFrame(60);
        byte[] wrapped = Wrap(frame, Fx25BlockSize.Data128Check32, out _);

        Assert.True(Fx25Decoder.TryUnwrap(wrapped, out ReadOnlySpan<byte> payload, out int correctedBytes));

        Assert.Equal(0, correctedBytes);
        Assert.Equal(frame, payload.ToArray());
    }

    [Fact]
    public void AFrameWithTooManyErrors_IsRejected()
    {
        // The safety property reaches the decoder as well: an uncorrectable block must not
        // produce a payload, even if the AX.25 FCS bytes were among the errors.
        Random random = new(Seed + 1);
        byte[] frame = CreateFrame(60);
        byte[] wrapped = Wrap(frame, Fx25BlockSize.Data128Check32, out ReedSolomonCodec codec);

        int errorCount = (codec.ParityBytes / 2) + 1;
        int[] positions = DistinctPositions(random, codec.PayloadBytes, errorCount);
        for (int index = 0; index < positions.Length; index++)
        {
            wrapped[Fx25CorrelationTag.TagLength + positions[index]] ^= (byte)(1 + random.Next(255));
        }

        Assert.False(Fx25Decoder.TryUnwrap(wrapped, out ReadOnlySpan<byte> payload, out int correctedBytes));
        Assert.True(payload.IsEmpty);
        Assert.Equal(0, correctedBytes);
    }

    [Fact]
    public void ATruncatedBlock_IsRejected()
    {
        byte[] frame = CreateFrame(40);
        byte[] wrapped = Wrap(frame, Fx25BlockSize.Data128Check32, out _);

        // Everything but the last parity byte: the block is not the length the tag
        // announces, so it is refused rather than decoded from a partial codeword.
        Assert.False(Fx25Decoder.TryUnwrap(wrapped.AsSpan(0, wrapped.Length - 1), out _, out _));
    }

    [Fact]
    public void ATagWithNoBlock_IsRejected()
    {
        byte[] tag = new byte[Fx25CorrelationTag.TagLength];
        Fx25CorrelationTag chosen = Fx25CorrelationTag.For(Fx25BlockSize.Data64Check16);
        for (int index = 0; index < tag.Length; index++)
        {
            tag[index] = (byte)(chosen.Value >> (8 * index));
        }

        Assert.False(Fx25Decoder.TryUnwrap(tag, out _, out _));
    }

    [Fact]
    public void ABlockWhoseCorrectedFrameFailsItsFcs_IsRejected()
    {
        // A block whose Reed–Solomon parity is valid but whose AX.25 FCS is not: the
        // decoder must refuse it, because the FCS is the independent check that a
        // self-consistent correction actually recovered the frame.
        byte[] frame = CreateFrame(40);
        byte[] wrapped = Wrap(frame, Fx25BlockSize.Data128Check32, out _, corruptFcs: true);

        Assert.False(Fx25Decoder.TryUnwrap(wrapped, out ReadOnlySpan<byte> payload, out _));
        Assert.True(payload.IsEmpty);
    }

    /// <summary>
    /// Wraps an AX.25 frame exactly as an FX.25 transmitter would: tag, HDLC envelope
    /// (leading flag, stuffed frame, trailing flag, flag padding) and parity.
    /// </summary>
    private static byte[] Wrap(byte[] frame, Fx25BlockSize blockSize, out ReedSolomonCodec codec, bool corruptFcs = false)
    {
        codec = ReedSolomonCodec.For(blockSize);

        byte[] envelope = BuildEnvelope(frame, codec.PayloadBytes, corruptFcs);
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

    /// <summary>
    /// The HDLC envelope of an FX.25 data part, padded to the payload length with flags.
    /// </summary>
    private static byte[] BuildEnvelope(byte[] frame, int payloadBytes, bool corruptFcs)
    {
        // The AX.25 frame with its FCS, bit-stuffed, between two flags, then padded.
        byte[] withFcs = new byte[frame.Length + 2];
        frame.CopyTo(withFcs, 0);
        ushort fcs = HdlcFramer.ComputeFcs(frame);
        withFcs[frame.Length] = (byte)(fcs & 0xFF);
        withFcs[frame.Length + 1] = (byte)(fcs >> 8);

        if (corruptFcs)
        {
            // The frame inside the envelope is still RS-valid, but its own FCS does not
            // verify: the decoder must reject it because FEC alone cannot prove the frame.
            withFcs[frame.Length + 1] ^= 0xFF;
        }

        int capacityBits = payloadBytes * 8;

        List<byte> bits = [];
        AppendFlag(bits);
        AppendStuffed(bits, withFcs);
        AppendFlag(bits);

        // Pad with further flag bits until the data part is full. The padding is a
        // continuous flag stream, so it stops mid-flag to land exactly on the block size;
        // the receiver stops reading at the first trailing flag and never sees it.
        if (bits.Count > capacityBits)
        {
            throw new InvalidOperationException(
                $"The frame does not fit the {payloadBytes}-byte FX.25 data part.");
        }

        int pad = 0;
        while (bits.Count < capacityBits)
        {
            bits.Add(FlagPattern[pad % FlagPattern.Length]);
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
        // 0x7E = 01111110, least-significant bit first.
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

    /// <summary>
    /// A syntactically valid AX.25 UI frame with a correct FCS: destination, source, control
    /// byte, PID and an information field of the requested length.
    /// </summary>
    private static byte[] CreateFrame(int informationLength = 50)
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

        byte ssid = (byte)((last ? 0x60 : 0x00) | 0x01);
        frame.Add(ssid);
    }

    private static int[] DistinctPositions(Random random, int length, int count)
    {
        HashSet<int> chosen = [];
        while (chosen.Count < count)
        {
            chosen.Add(random.Next(length));
        }

        return [.. chosen];
    }
}
