// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Modems.Fx25;

using Xunit;

namespace AetherAprs.Tests.Modems.Fx25;

public class ReedSolomonCodecTests
{
    /// <summary>The seed every pseudo-random draw in this file uses.</summary>
    private const int Seed = 20261204;

    /// <summary>The number of payloads the round-trip case exercises.</summary>
    private const int RoundTripCount = 500;

    /// <summary>
    /// The block sizes the round-trip case exercises: one per parity length, so every
    /// generator polynomial the codec can build is used.
    /// </summary>
    private static readonly Fx25BlockSize[] RoundTripSizes =
    [
        Fx25BlockSize.Data32Check16,
        Fx25BlockSize.Data128Check32,
        Fx25BlockSize.Data191Check64,
    ];

    [Fact]
    public void RoundTrip_IsBitIdentical()
    {
        Random random = new(Seed);
        int completed = 0;
        int index = 0;

        while (completed < RoundTripCount)
        {
            Fx25BlockSize blockSize = RoundTripSizes[index % RoundTripSizes.Length];
            index++;

            ReedSolomonCodec codec = ReedSolomonCodec.For(blockSize);
            int payloadLength = 1 + random.Next(codec.PayloadBytes);
            byte[] payload = new byte[payloadLength];
            random.NextBytes(payload);

            byte[] block = codec.Encode(payload);
            Assert.Equal(codec.BlockLength, block.Length);

            byte[] corrected = new byte[codec.PayloadBytes];
            Assert.True(codec.TryDecode(block, corrected, out int correctedBytes));

            Assert.Equal(0, correctedBytes);
            Assert.Equal(payload, corrected.AsSpan(0, payloadLength).ToArray());
            completed++;
        }
    }

    [Fact]
    public void HalfTheParityInErrors_IsCorrected()
    {
        Random random = new(Seed + 1);

        foreach (Fx25BlockSize blockSize in RoundTripSizes)
        {
            ReedSolomonCodec codec = ReedSolomonCodec.For(blockSize);
            byte[] payload = Fill(codec.PayloadBytes, random);
            byte[] block = codec.Encode(payload);

            int errorCount = codec.ParityBytes / 2;
            int[] positions = DistinctPositions(random, block.Length, errorCount);
            foreach (int position in positions)
            {
                block[position] ^= (byte)(1 + random.Next(255));
            }

            byte[] corrected = new byte[codec.PayloadBytes];
            Assert.True(codec.TryDecode(block, corrected, out int correctedBytes));

            // The count is the number of bytes the correction changed, not an estimate.
            Assert.Equal(errorCount, correctedBytes);
            Assert.Equal(payload, corrected);
        }
    }

    [Fact]
    public void OneMoreThanHalfTheParity_IsRejected()
    {
        // The safety property: a block with more errors than the code can correct must be
        // refused. A decoder that "best-efforts" it returns a wrong frame that may still
        // pass an outer FCS, which is the worst outcome there is.
        Random random = new(Seed + 2);

        foreach (Fx25BlockSize blockSize in RoundTripSizes)
        {
            ReedSolomonCodec codec = ReedSolomonCodec.For(blockSize);
            int errorCount = (codec.ParityBytes / 2) + 1;

            for (int attempt = 0; attempt < 20; attempt++)
            {
                byte[] payload = Fill(codec.PayloadBytes, random);
                byte[] block = codec.Encode(payload);

                int[] positions = DistinctPositions(random, block.Length, errorCount);
                foreach (int position in positions)
                {
                    block[position] ^= (byte)(1 + random.Next(255));
                }

                byte[] corrected = new byte[codec.PayloadBytes];
                Assert.False(codec.TryDecode(block, corrected, out int correctedBytes));
                Assert.Equal(0, correctedBytes);
            }
        }
    }

    [Fact]
    public void AGoldenVector_MatchesAnIndependentEncoding()
    {
        // The vectors were produced by a linear solve of the syndrome equations and
        // cross-checked against a separate LFSR encoder, so they pin the field, the
        // generator roots and the shortening rule without sharing code with the codec.
        foreach (GoldenVector vector in GoldenVectors)
        {
            ReedSolomonCodec codec = ReedSolomonCodec.For(vector.BlockSize);
            byte[] block = codec.Encode(vector.Payload);

            Assert.Equal(codec.PayloadBytes + codec.ParityBytes, block.Length);
            Assert.Equal(vector.Payload, block.AsSpan(0, vector.Payload.Length).ToArray());
            Assert.Equal(vector.Parity, block.AsSpan(codec.PayloadBytes).ToArray());

            byte[] corrected = new byte[codec.PayloadBytes];
            Assert.True(codec.TryDecode(block, corrected, out int correctedBytes));
            Assert.Equal(0, correctedBytes);
            Assert.Equal(vector.Payload, corrected.AsSpan(0, vector.Payload.Length).ToArray());
        }
    }

    [Fact]
    public void ACleanBlock_ReportsNoCorrectedBytes()
    {
        ReedSolomonCodec codec = ReedSolomonCodec.For(Fx25BlockSize.Data64Check16);
        byte[] payload = Fill(codec.PayloadBytes, new Random(Seed + 3));
        byte[] block = codec.Encode(payload);

        byte[] corrected = new byte[codec.PayloadBytes];
        Assert.True(codec.TryDecode(block, corrected, out int correctedBytes));
        Assert.Equal(0, correctedBytes);
        Assert.Equal(payload, corrected);
    }

    [Fact]
    public void Encode_PayloadTooLong_Throws()
    {
        ReedSolomonCodec codec = ReedSolomonCodec.For(Fx25BlockSize.Data32Check16);

        Assert.Throws<ArgumentException>(
            () => codec.Encode(new byte[codec.PayloadBytes + 1]));
    }

    [Fact]
    public void TryDecode_WrongBlockLength_IsRejected()
    {
        ReedSolomonCodec codec = ReedSolomonCodec.For(Fx25BlockSize.Data32Check16);
        byte[] block = codec.Encode(Fill(codec.PayloadBytes, new Random(Seed + 4)));

        Assert.False(codec.TryDecode(block.AsSpan(1), new byte[codec.PayloadBytes], out _));
        Assert.False(codec.TryDecode([], new byte[codec.PayloadBytes], out _));
    }

    [Fact]
    public void TryDecode_DestinationTooSmall_IsRejected()
    {
        ReedSolomonCodec codec = ReedSolomonCodec.For(Fx25BlockSize.Data32Check16);
        byte[] block = codec.Encode(Fill(codec.PayloadBytes, new Random(Seed + 5)));

        Assert.False(codec.TryDecode(block, new byte[codec.PayloadBytes - 1], out _));
    }

    [Fact]
    public void TheCodecGeometry_ComesFromTheTagTable()
    {
        foreach (Fx25BlockSize blockSize in Enum.GetValues<Fx25BlockSize>())
        {
            Fx25CorrelationTag tag = Fx25CorrelationTag.For(blockSize);
            ReedSolomonCodec codec = ReedSolomonCodec.For(blockSize);

            Assert.Equal(tag.PayloadBytes, codec.PayloadBytes);
            Assert.Equal(tag.ParityBytes, codec.ParityBytes);
            Assert.Equal(tag.PayloadBytes + tag.ParityBytes, codec.BlockLength);
        }
    }

    private static byte[] Fill(int length, Random random)
    {
        byte[] payload = new byte[length];
        random.NextBytes(payload);
        return payload;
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

    /// <summary>One committed payload and the parity an independent encoder produces.</summary>
    private sealed record GoldenVector(Fx25BlockSize BlockSize, byte[] Payload, byte[] Parity);

    private static readonly GoldenVector[] GoldenVectors =
    [
        new(
            Fx25BlockSize.Data32Check16,
            [
                0x41, 0x65, 0x74, 0x68, 0x65, 0x72, 0x41, 0x70, 0x72, 0x73, 0x20, 0x46,
                0x58, 0x2E, 0x32, 0x35, 0x20, 0x67, 0x6F, 0x6C, 0x64, 0x65, 0x6E, 0x20,
                0x76, 0x65, 0x63, 0x74, 0x6F, 0x72, 0x20, 0x31,
            ],
            [
                0x90, 0x45, 0x5C, 0x91, 0x5B, 0x17, 0x86, 0xB8, 0xB5, 0xDC, 0x99, 0xE2,
                0x8F, 0x39, 0x7F, 0xE3,
            ]),
        new(
            Fx25BlockSize.Data128Check32,
            [
                0x41, 0x65, 0x74, 0x68, 0x65, 0x72, 0x41, 0x70, 0x72, 0x73, 0x20, 0x46,
                0x58, 0x2E, 0x32, 0x35, 0x20, 0x67, 0x6F, 0x6C, 0x64, 0x65, 0x6E, 0x20,
                0x76, 0x65, 0x63, 0x74, 0x6F, 0x72, 0x20, 0x32, 0x3A, 0x20, 0x61, 0x20,
                0x73, 0x68, 0x6F, 0x72, 0x74, 0x65, 0x6E, 0x65, 0x64, 0x20, 0x52, 0x53,
                0x28, 0x31, 0x36, 0x30, 0x2C, 0x31, 0x32, 0x38, 0x29, 0x20, 0x70, 0x61,
                0x79, 0x6C, 0x6F, 0x61, 0x64, 0x20, 0x63, 0x61, 0x72, 0x72, 0x79, 0x69,
                0x6E, 0x67, 0x20, 0x70, 0x72, 0x69, 0x6E, 0x74, 0x61, 0x62, 0x6C, 0x65,
                0x20, 0x41, 0x53, 0x43, 0x49, 0x49, 0x20, 0x73, 0x6F, 0x20, 0x61, 0x20,
                0x64, 0x69, 0x66, 0x66, 0x20, 0x72, 0x65, 0x61, 0x64, 0x73, 0x20, 0x61,
                0x73, 0x20, 0x74, 0x65, 0x78, 0x74, 0x2E, 0x2E, 0x2E, 0x2E, 0x2E, 0x2E,
                0x2E, 0x2E, 0x2E, 0x2E, 0x2E, 0x2E, 0x2E, 0x2E,
            ],
            [
                0x59, 0x0E, 0xCA, 0x79, 0xD0, 0x8B, 0xBB, 0xC6, 0xE9, 0x86, 0x61, 0x1D,
                0x5A, 0x1F, 0x4C, 0x17, 0x6B, 0xB1, 0x88, 0xBA, 0x4E, 0x28, 0x2C, 0x09,
                0xE8, 0xBF, 0x82, 0xCD, 0xD2, 0x6C, 0xFC, 0xBA,
            ]),
        new(
            Fx25BlockSize.Data191Check64,
            [
                0x03, 0x0A, 0x11, 0x18, 0x1F, 0x26, 0x2D, 0x34, 0x3B, 0x42, 0x49, 0x50,
                0x57, 0x5E, 0x65, 0x6C, 0x73, 0x7A, 0x81, 0x88, 0x8F, 0x96, 0x9D, 0xA4,
                0xAB, 0xB2, 0xB9, 0xC0, 0xC7, 0xCE, 0xD5, 0xDC, 0xE3, 0xEA, 0xF1, 0xF8,
                0xFF, 0x06, 0x0D, 0x14, 0x1B, 0x22, 0x29, 0x30, 0x37, 0x3E, 0x45, 0x4C,
                0x53, 0x5A, 0x61, 0x68, 0x6F, 0x76, 0x7D, 0x84, 0x8B, 0x92, 0x99, 0xA0,
                0xA7, 0xAE, 0xB5, 0xBC, 0xC3, 0xCA, 0xD1, 0xD8, 0xDF, 0xE6, 0xED, 0xF4,
                0xFB, 0x02, 0x09, 0x10, 0x17, 0x1E, 0x25, 0x2C, 0x33, 0x3A, 0x41, 0x48,
                0x4F, 0x56, 0x5D, 0x64, 0x6B, 0x72, 0x79, 0x80, 0x87, 0x8E, 0x95, 0x9C,
                0xA3, 0xAA, 0xB1, 0xB8, 0xBF, 0xC6, 0xCD, 0xD4, 0xDB, 0xE2, 0xE9, 0xF0,
                0xF7, 0xFE, 0x05, 0x0C, 0x13, 0x1A, 0x21, 0x28, 0x2F, 0x36, 0x3D, 0x44,
                0x4B, 0x52, 0x59, 0x60, 0x67, 0x6E, 0x75, 0x7C, 0x83, 0x8A, 0x91, 0x98,
                0x9F, 0xA6, 0xAD, 0xB4, 0xBB, 0xC2, 0xC9, 0xD0, 0xD7, 0xDE, 0xE5, 0xEC,
                0xF3, 0xFA, 0x01, 0x08, 0x0F, 0x16, 0x1D, 0x24, 0x2B, 0x32, 0x39, 0x40,
                0x47, 0x4E, 0x55, 0x5C, 0x63, 0x6A, 0x71, 0x78, 0x7F, 0x86, 0x8D, 0x94,
                0x9B, 0xA2, 0xA9, 0xB0, 0xB7, 0xBE, 0xC5, 0xCC, 0xD3, 0xDA, 0xE1, 0xE8,
                0xEF, 0xF6, 0xFD, 0x04, 0x0B, 0x12, 0x19, 0x20, 0x27, 0x2E, 0x35,
            ],
            [
                0xF1, 0xCE, 0x97, 0xF1, 0xD4, 0x60, 0x30, 0x19, 0x37, 0xBE, 0xF1, 0x20,
                0xA0, 0xB9, 0x0B, 0xC8, 0xE9, 0x79, 0x05, 0x8E, 0x7F, 0x37, 0x3D, 0xD2,
                0xA0, 0x1E, 0x0E, 0xEF, 0x53, 0xC6, 0x69, 0x72, 0x62, 0x57, 0x2C, 0xFF,
                0x05, 0x45, 0x38, 0x88, 0xCA, 0xC0, 0x2C, 0xB7, 0x9E, 0x9C, 0x82, 0x69,
                0x24, 0x7F, 0x1C, 0x7B, 0x92, 0x10, 0x46, 0x84, 0x2E, 0x19, 0x9C, 0x3A,
                0x02, 0x07, 0xD9, 0x4C,
            ]),
    ];
}
