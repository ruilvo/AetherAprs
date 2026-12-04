// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using AetherAprs.Modems.Fx25;

using Xunit;

namespace AetherAprs.Tests.Modems.Fx25;

public class CorrelationTagTests
{
    [Fact]
    public void EverySupportedBlockSize_HasADistinctTag()
    {
        // Two formats sharing a tag would make the decoder unable to know which block
        // geometry follows, which is a silent interoperability failure rather than a crash.
        HashSet<ulong> values = [.. Enum.GetValues<Fx25BlockSize>()
            .Select(size => Fx25CorrelationTag.For(size).Value)];

        Assert.Equal(Enum.GetValues<Fx25BlockSize>().Length, values.Count);
    }

    [Fact]
    public void EveryTag_Is32BitsAwayFromEveryOtherTag()
    {
        // The specification spaces the tags so a tag with a few bit errors is still nearest
        // to its own format; the property is asserted rather than trusted.
        Fx25BlockSize[] sizes = [.. Enum.GetValues<Fx25BlockSize>()];
        for (int left = 0; left < sizes.Length; left++)
        {
            for (int right = left + 1; right < sizes.Length; right++)
            {
                ulong difference = Fx25CorrelationTag.For(sizes[left]).Value
                    ^ Fx25CorrelationTag.For(sizes[right]).Value;

                Assert.Equal(32, BitOperations.PopCount(difference));
            }
        }
    }

    [Fact]
    public void ATagIsRecognisedOnlyAtItsOwnLength()
    {
        byte[] encoded = Encode(Fx25CorrelationTag.For(Fx25BlockSize.Data32Check16));

        for (int length = 0; length < Fx25CorrelationTag.TagLength; length++)
        {
            // A truncated tag is a different 64-bit value, not a prefix of one: accepting it
            // would let a seven-byte fragment decide the geometry of the bytes after it.
            Assert.False(Fx25CorrelationTag.For(Fx25BlockSize.Data32Check16)
                .Matches(encoded.AsSpan(0, length)));
        }

        Assert.True(Fx25CorrelationTag.For(Fx25BlockSize.Data32Check16).Matches(encoded));
    }

    [Fact]
    public void ATag_IsWrittenLeastSignificantByteFirst()
    {
        // The tag goes out least-significant byte first, so the first byte on the air is
        // the low byte of the value. Getting this backwards produces a tag that looks right
        // as a number and decodes nothing.
        Fx25CorrelationTag tag = Fx25CorrelationTag.For(Fx25BlockSize.Data239Check16);
        byte[] encoded = Encode(tag);

        for (int index = 0; index < Fx25CorrelationTag.TagLength; index++)
        {
            Assert.Equal((byte)(tag.Value >> (8 * index)), encoded[index]);
        }
    }

    [Fact]
    public void TryMatch_FindsTheTagAFrameStartsWith()
    {
        Fx25CorrelationTag expected = Fx25CorrelationTag.For(Fx25BlockSize.Data128Check64);
        byte[] encoded = Encode(expected);

        Assert.True(Fx25CorrelationTag.TryMatch(encoded, out Fx25CorrelationTag matched));
        Assert.Equal(expected, matched);
    }

    [Fact]
    public void TryMatch_OnAnUnknownTag_ReportsNoMatch()
    {
        // An unrecognised tag is not FX.25 at all; the caller must fall back to plain AX.25
        // rather than guessing a geometry (ADR-0013 rule 4).
        byte[] unknown = [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09];

        Assert.False(Fx25CorrelationTag.TryMatch(unknown, out _));
    }

    [Fact]
    public void TryMatch_OnATruncatedTag_ReportsNoMatch() =>
        Assert.False(Fx25CorrelationTag.TryMatch(
            Encode(Fx25CorrelationTag.For(Fx25BlockSize.Data64Check32)).AsSpan(0, 7), out _));

    [Fact]
    public void TheBlockGeometry_MatchesThePublishedPayloadAndParityCounts()
    {
        // Pinned explicitly: the numbers are the specification's, and a typo in the table
        // would otherwise only show up as a decoder that never succeeds.
        AssertGeometry(Fx25BlockSize.Data239Check16, 239, 16);
        AssertGeometry(Fx25BlockSize.Data128Check16, 128, 16);
        AssertGeometry(Fx25BlockSize.Data64Check16, 64, 16);
        AssertGeometry(Fx25BlockSize.Data32Check16, 32, 16);
        AssertGeometry(Fx25BlockSize.Data223Check32, 223, 32);
        AssertGeometry(Fx25BlockSize.Data128Check32, 128, 32);
        AssertGeometry(Fx25BlockSize.Data64Check32, 64, 32);
        AssertGeometry(Fx25BlockSize.Data32Check32, 32, 32);
        AssertGeometry(Fx25BlockSize.Data191Check64, 191, 64);
        AssertGeometry(Fx25BlockSize.Data128Check64, 128, 64);
        AssertGeometry(Fx25BlockSize.Data64Check64, 64, 64);
    }

    [Fact]
    public void For_AnUndefinedValue_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Fx25CorrelationTag.For((Fx25BlockSize)0x7F));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fx25CorrelationTag.For((Fx25BlockSize)0));
    }

    private static void AssertGeometry(Fx25BlockSize blockSize, int payloadBytes, int parityBytes)
    {
        Fx25CorrelationTag tag = Fx25CorrelationTag.For(blockSize);

        Assert.Equal(blockSize, tag.BlockSize);
        Assert.Equal(payloadBytes, tag.PayloadBytes);
        Assert.Equal(parityBytes, tag.ParityBytes);
    }

    private static byte[] Encode(Fx25CorrelationTag tag)
    {
        byte[] encoded = new byte[Fx25CorrelationTag.TagLength];
        for (int index = 0; index < encoded.Length; index++)
        {
            encoded[index] = (byte)(tag.Value >> (8 * index));
        }

        return encoded;
    }
}
