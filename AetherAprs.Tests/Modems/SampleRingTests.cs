// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading.Tasks;

using AetherAprs.Modems;

using Xunit;

namespace AetherAprs.Tests.Modems;

public class SampleRingTests
{
    [Fact]
    public void Overflow_DropsTheOldestAndCounts()
    {
        const int capacity = 4;
        const int extra = 3;
        SampleRing ring = new(capacity);

        for (int i = 0; i < capacity + extra; i++)
        {
            Assert.True(ring.TryWrite([(float)i, (float)i]));
        }

        // The three oldest blocks were overwritten, and the loss is counted rather than
        // hidden: a consumer reads the count as the drop statistic.
        Assert.Equal(extra, ring.DroppedBlocks);

        // The newest blocks are intact, in order.
        for (int i = extra; i < capacity + extra; i++)
        {
            Assert.True(ring.TryRead(out float[]? block));
            Assert.NotNull(block);
            Assert.Equal((float)i, block[0]);
        }

        Assert.False(ring.TryRead(out _));
    }

    [Fact]
    public async Task AConcurrentReaderAndWriter_NeitherThrows()
    {
        SampleRing ring = new(capacityBlocks: 2);

        Task writer = Task.Run(() =>
        {
            for (int i = 0; i < 5_000; i++)
            {
                ring.TryWrite([(float)i]);
            }
        }, TestContext.Current.CancellationToken);

        Task reader = Task.Run(async () =>
        {
            while (await ring.WaitToReadAsync(TestContext.Current.CancellationToken))
            {
                while (ring.TryRead(out _))
                {
                }
            }
        }, TestContext.Current.CancellationToken);

        await writer;
        ring.Complete();
        await reader;
    }

    [Fact]
    public void AWriteAfterCompletion_IsCounted()
    {
        SampleRing ring = new(capacityBlocks: 2);
        ring.Complete();

        Assert.False(ring.TryWrite([1f]));

        // A producer that keeps writing into a stopped consumer is a fact the statistics
        // must show, not something to swallow.
        Assert.Equal(1, ring.DroppedBlocks);
    }
}
