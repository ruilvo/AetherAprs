// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Modems;

using Xunit;

namespace AetherAprs.Tests.Seams;

/// <summary>
/// Invariant: the DSP worker and the ring it drains agree about every block — a
/// stopping port loses nothing that was queued, and a block offered after the stop is
/// counted instead of disappearing.
/// </summary>
public sealed class DspWorkerSeamTests
{
    [Fact]
    public async Task StoppingTheWorker_DrainsEveryQueuedBlock()
    {
        const int blockCount = 8;
        int processed = 0;
        SampleRing ring = new(capacityBlocks: blockCount);
        await using ModemDspWorker worker = new(ring, _ => Interlocked.Increment(ref processed));

        worker.Start();
        for (int i = 0; i < blockCount; i++)
        {
            Assert.True(ring.TryWrite([(float)i]));
        }

        await worker.StopAsync();

        Assert.Equal(blockCount, processed);
        Assert.Equal(0, worker.DroppedBlocks);
    }

    [Fact]
    public async Task AStoppedWorker_RejectsNothingSilently()
    {
        int processed = 0;
        SampleRing ring = new(capacityBlocks: 2);
        ModemDspWorker worker = new(ring, _ => Interlocked.Increment(ref processed));

        worker.Start();
        await worker.StopAsync();

        // The ring is closed by the stop, so the offer fails; the failure is a counted
        // drop rather than a block nobody heard about.
        Assert.False(ring.TryWrite([1f]));
        Assert.Equal(1, worker.DroppedBlocks);
        Assert.Equal(0, processed);
    }
}
