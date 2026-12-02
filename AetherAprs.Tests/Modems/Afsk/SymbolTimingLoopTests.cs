// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Modems.Afsk;

using Xunit;

namespace AetherAprs.Tests.Modems.Afsk;

/// <summary>
/// The symbol-timing loop must follow a real clock and must not invent a lock from
/// noise: the two facts are the acceptance criteria of ADR-0002.
/// </summary>
public sealed class SymbolTimingLoopTests
{
    private const double NominalBitPeriod = 40.0;

    [Fact]
    public void AOnePercentFastClock_IsTrackedWithinAFrame()
    {
        const double FastBitPeriod = NominalBitPeriod * 0.99;
        SymbolTimingLoop loop = new(NominalBitPeriod);

        FeedAlternatingSymbols(loop, symbols: 400, FastBitPeriod);

        Assert.True(
            loop.Locked,
            $"locked={loop.Locked} error={loop.TimingError:F4} period={loop.BitPeriodEstimate:F3} transitions={loop.TransitionsSeen}.");
        Assert.True(Math.Abs(loop.TimingError) < 0.1, $"Timing error was {loop.TimingError:F4} bits.");
        Assert.True(
            Math.Abs(loop.BitPeriodEstimate - FastBitPeriod) / FastBitPeriod < 0.02,
            $"Bit period estimate was {loop.BitPeriodEstimate:F3} samples, expected {FastBitPeriod:F3}.");
    }

    [Fact]
    public void AZeroErrorClock_DoesNotWander()
    {
        SymbolTimingLoop loop = new(NominalBitPeriod);

        FeedAlternatingSymbols(loop, symbols: 1000, NominalBitPeriod);

        Assert.True(
            loop.Locked,
            $"locked={loop.Locked} error={loop.TimingError:F4} period={loop.BitPeriodEstimate:F3} transitions={loop.TransitionsSeen}.");
        Assert.True(Math.Abs(loop.TimingError) <= 0.02, $"Timing error was {loop.TimingError:F4} bits.");
        Assert.True(Math.Abs(loop.BitPeriodEstimate - NominalBitPeriod) <= 0.1);
    }

    [Fact]
    public void NoiseAlone_NeverLocks()
    {
        SymbolTimingLoop loop = new(NominalBitPeriod);
        Random random = new(20261202);

        for (int sample = 0; sample < 1000; sample++)
        {
            loop.Process((float)((random.NextDouble() * 2.0) - 1.0));
        }

        Assert.True(loop.TransitionsSeen > 20, $"Only {loop.TransitionsSeen} transitions were seen.");
        Assert.False(loop.Locked);
    }

    /// <summary>
    /// Feeds a deterministic NRZI stream: every even symbol toggles the tone (a 0 bit),
    /// so a transition lands on each of those symbol boundaries, and the sample count
    /// between boundaries is the caller's bit period.
    /// </summary>
    private static void FeedAlternatingSymbols(SymbolTimingLoop loop, int symbols, double bitPeriod)
    {
        bool toneHigh = false;
        double nextBoundary = bitPeriod;
        int sample = 0;

        for (int symbol = 0; symbol < symbols; symbol++)
        {
            if (symbol % 2 == 0)
            {
                toneHigh = !toneHigh;
            }

            while (sample < nextBoundary)
            {
                loop.Process(toneHigh ? 1f : -1f);
                sample++;
            }

            nextBoundary += bitPeriod;
        }
    }
}
