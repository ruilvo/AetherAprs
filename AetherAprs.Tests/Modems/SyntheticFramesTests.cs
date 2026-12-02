// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Modems.Afsk;

using Xunit;

namespace AetherAprs.Tests.Modems;

public class SyntheticFramesTests
{
    [Fact]
    public void EveryPattern_RoundTripsThroughHdlc()
    {
        // A payload that cannot survive the framer is not a measurement, it is a bug in
        // the corpus.
        AssertRoundTrips(SyntheticFrames.Alphanumeric);
        AssertRoundTrips(SyntheticFrames.Stuffed);
        AssertRoundTrips(SyntheticFrames.Beacon);
        AssertRoundTrips(SyntheticFrames.MaximumLength);
    }

    [Fact]
    public void TheLongestPattern_IsTheLargestAprsInformationField() =>
        Assert.Equal(256, SyntheticFrames.MaximumLength.Length);

    [Fact]
    public void TheStuffedPattern_ContainsTheOctetsThatForceStuffing()
    {
        ReadOnlySpan<byte> payload = SyntheticFrames.Stuffed;

        Assert.Contains((byte)0x7E, payload.ToArray());
        Assert.Contains((byte)0xFF, payload.ToArray());
    }

    private static void AssertRoundTrips(ReadOnlySpan<byte> payload)
    {
        byte[] expected = payload.ToArray();
        byte[] bits = HdlcFramer.Encode(expected);

        HdlcDeframer deframer = new();
        List<byte[]> frames = [];
        foreach (byte bit in bits)
        {
            if (deframer.Feed(bit) is { } frame)
            {
                frames.Add(frame);
            }
        }

        Assert.Contains(frames, frame => frame.AsSpan().SequenceEqual(expected));
    }
}
