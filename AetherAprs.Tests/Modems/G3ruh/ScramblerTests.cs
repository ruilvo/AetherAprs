// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Modems.G3ruh;

using Xunit;

namespace AetherAprs.Tests.Modems.G3ruh;

/// <summary>
/// The G3RUH scrambler is the reason the mode works at all (ADR-0018): it guarantees
/// the transitions the timing loop needs, and it is self-synchronising, so a receiver
/// that joins mid-transmission converges without a preamble of its own.
/// </summary>
public sealed class ScramblerTests
{
    /// <summary>Ten mebibytes of data, the volume the roadmap names.</summary>
    private const long RoundTripBits = 10L * 1024 * 1024 * 8;

    /// <summary>
    /// The shift register length. A descrambler that starts with an arbitrary register
    /// converges after this many received bits, because from then on the register holds
    /// only bits the receiver itself heard.
    /// </summary>
    private const int RegisterLength = 17;

    [Fact]
    public void RoundTrip_IsBitExactForTenMegabytes()
    {
        const int ChunkBits = 64 * 1024;
        G3RuhScrambler scrambler = new();
        G3RuhDescrambler descrambler = new();
        Random random = new(20261204);
        byte[] source = new byte[ChunkBits];
        byte[] scrambled = new byte[ChunkBits];
        byte[] recovered = new byte[ChunkBits];

        long processed = 0;
        while (processed < RoundTripBits)
        {
            int count = (int)Math.Min(ChunkBits, RoundTripBits - processed);

            for (int index = 0; index < count; index++)
            {
                source[index] = (byte)random.Next(2);
            }

            for (int index = 0; index < count; index++)
            {
                scrambled[index] = scrambler.Scramble(source[index]);
            }

            for (int index = 0; index < count; index++)
            {
                recovered[index] = descrambler.Descramble(scrambled[index]);
            }

            Assert.True(
                recovered.AsSpan(0, count).SequenceEqual(source.AsSpan(0, count)),
                $"Scrambler round trip diverged after {processed + count} bits.");

            processed += count;
        }

        Assert.Equal(RoundTripBits, processed);
    }

    [Fact]
    public void AnArbitraryMidStreamStart_ConvergesWithinOneFrame()
    {
        const int SourceBits = 400;
        Random random = new(20261205);
        byte[] source = new byte[SourceBits];
        for (int index = 0; index < SourceBits; index++)
        {
            source[index] = (byte)random.Next(2);
        }

        G3RuhScrambler scrambler = new();
        byte[] scrambled = new byte[SourceBits];
        for (int index = 0; index < SourceBits; index++)
        {
            scrambled[index] = scrambler.Scramble(source[index]);
        }

        // A receiver that joins the transmission at each of the 17 bit offsets a
        // register can be misaligned by. Its own register starts empty, which is the
        // worst case: it never saw the beginning of the transmission.
        for (int offset = 0; offset < RegisterLength; offset++)
        {
            G3RuhDescrambler descrambler = new();

            for (int index = offset; index < SourceBits; index++)
            {
                byte bit = descrambler.Descramble(scrambled[index]);

                // The register needs RegisterLength received bits before every bit it
                // uses belongs to the transmission the receiver joined. From then on the
                // recovered output cannot differ from the source.
                if (index >= offset + RegisterLength)
                {
                    Assert.True(
                        bit == source[index],
                        $"Offset {offset}: bit {index} was not recovered after convergence.");
                }
            }
        }
    }

    [Fact]
    public void Reset_ClearsTheShiftRegister()
    {
        Random random = new(20261206);
        byte[] input = new byte[64];
        for (int index = 0; index < input.Length; index++)
        {
            input[index] = (byte)random.Next(2);
        }

        G3RuhScrambler scrambler = new();
        byte[] first = Scramble(scrambler, input);

        // A second pass without a reset continues the register, so it must differ; that
        // is what makes the reset assertion below meaningful rather than vacuous.
        byte[] continued = Scramble(scrambler, input);
        Assert.False(continued.AsSpan().SequenceEqual(first), "Continuous scrambling repeated itself.");

        scrambler.Reset();
        byte[] afterReset = Scramble(scrambler, input);
        Assert.Equal(first, afterReset);
    }

    private static byte[] Scramble(G3RuhScrambler scrambler, ReadOnlySpan<byte> input)
    {
        byte[] output = new byte[input.Length];
        for (int index = 0; index < input.Length; index++)
        {
            output[index] = scrambler.Scramble(input[index]);
        }

        return output;
    }
}
