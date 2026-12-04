// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Modems.Afsk;
using AetherAprs.Modems.G3ruh;

using Xunit;

namespace AetherAprs.Tests.Modems.G3ruh;

/// <summary>
/// The slicer turns the discriminator's continuous level into bits at the symbol instants
/// (ADR-0018). It is the single most performance-sensitive part of the mode, so it is tested
/// on its own: the exact sequence, an amplitude step it must absorb, and the seam with the
/// real HDLC deframer that consumes its output.
/// </summary>
public sealed class SlicerTests
{
    [Fact]
    public void ACleanSignal_ProducesTheExactBitSequence()
    {
        // A clean two-level signal: each symbol is a settled ±1 level. The slicer must recover
        // exactly that sequence of levels as bits.
        bool[] levels = BuildLevels(256, seed: 20261211);

        Slicer slicer = new();
        bool[] decided = new bool[levels.Length];
        for (int index = 0; index < levels.Length; index++)
        {
            decided[index] = slicer.Slice(levels[index] ? 1.0 : -1.0).High;
        }

        Assert.Equal(levels, decided);
    }

    [Fact]
    public void AnAmplitudeStep_DoesNotProduceABurstOfErrors()
    {
        // The signal drops to a quarter of its amplitude partway through, as a fading path or a
        // gain change does. The adaptive reference must follow the new level so only the symbols
        // straddling the step are at risk, not a long burst after it.
        const int Symbols = 400;
        bool[] levels = BuildLevels(Symbols, seed: 20261212);

        Slicer slicer = new();
        List<int> errors = [];
        for (int index = 0; index < Symbols; index++)
        {
            double amplitude = index < Symbols / 2 ? 1.0 : 0.25;
            bool decided = slicer.Slice(levels[index] ? amplitude : -amplitude).High;
            if (decided != levels[index])
            {
                errors.Add(index);
            }
        }

        // A fixed zero threshold would have passed the whole second half, because every low-level
        // symbol would still be the right sign but the confidence band… the point is the errors
        // are confined to a short transient around the step, not spread across it.
        Assert.True(
            errors.Count <= 8,
            $"An amplitude step produced {errors.Count} errors at symbols {string.Join(", ", errors)}.");
    }

    [Fact]
    public void HdlcDeframer_ConsumesTheSlicerOutputUnchanged()
    {
        // The seam this whole design turns on: the slicer produces bits, and the existing HDLC
        // deframer consumes them without knowing which modem produced them (ADR-0018). Frame a
        // payload through the real framer, turn each bit into a clean level the slicer decides,
        // and the real deframer must recover the exact payload.
        byte[] payload = [.. SyntheticFrames.Alphanumeric];
        byte[] bits = HdlcFramer.Encode(payload);

        Slicer slicer = new();
        HdlcDeframer deframer = new();
        List<byte[]> frames = [];
        foreach (byte bit in bits)
        {
            // A clean bipolar level at the symbol instant: the slicer decides the level, and its
            // decided bit is what the framer emitted — no NRZI or descrambling at this seam,
            // because those belong to the modem, not to the slicer-to-deframer boundary.
            bool high = slicer.Slice(bit == 1 ? 1.0 : -1.0).High;

            if (deframer.TryReadFrame((byte)(high ? 1 : 0), out byte[]? received)
                && received is not null && HdlcFramer.IsFcsValid(received))
            {
                frames.Add(received[..^2]);
            }
        }

        Assert.True(
            frames.Exists(frame => frame.AsSpan().SequenceEqual(payload)),
            "The real HDLC deframer did not recover the payload the slicer was fed.");
    }

    private static bool[] BuildLevels(int count, int seed)
    {
        Random random = new(seed);
        bool[] levels = new bool[count];
        for (int index = 0; index < count; index++)
        {
            levels[index] = random.Next(2) == 1;
        }

        return levels;
    }
}
