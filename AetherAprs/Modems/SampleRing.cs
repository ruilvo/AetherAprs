// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace AetherAprs.Modems;

/// <summary>
/// The bounded hand-off between a capture device and the DSP worker (ADR-0011).
/// </summary>
/// <remarks>
/// This type owns both ends of the policy: the capacity, the drop rule and the
/// accounting. A capture callback writes here and never blocks, so a slow decode can
/// only cost the oldest blocks, and the loss is reported as
/// <see cref="DroppedBlocks"/> instead of stalling the device.
/// </remarks>
public sealed class SampleRing
{
    private readonly Channel<float[]> _channel;
    private readonly int _capacityBlocks;
    private long _droppedBlocks;

    /// <summary>Initializes a new instance of <see cref="SampleRing"/>.</summary>
    /// <param name="capacityBlocks">How many blocks may wait for the consumer.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="capacityBlocks"/> is not positive.
    /// </exception>
    public SampleRing(int capacityBlocks)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacityBlocks);

        _capacityBlocks = capacityBlocks;
        _channel = Channel.CreateBounded<float[]>(new BoundedChannelOptions(capacityBlocks)
        {
            // The consumer is the DSP worker and the producer is the capture callback, so
            // the ring is single-reader and single-writer by construction.
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false
        });
    }

    /// <summary>Gets how many blocks were discarded because the consumer fell behind.</summary>
    public long DroppedBlocks => Interlocked.Read(ref _droppedBlocks);

    /// <summary>
    /// Offers one block to the consumer.
    /// </summary>
    /// <param name="samples">The samples to hand over; copied so the caller may reuse its buffer.</param>
    /// <returns>False when the ring is closed; the write is counted as dropped either way.</returns>
    public bool TryWrite(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return false;
        }

        // DropOldest accepts the write and discards the head, so the drop has to be
        // counted before the write when the ring is already full.
        if (_channel.Reader.Count >= _capacityBlocks)
        {
            Interlocked.Increment(ref _droppedBlocks);
        }

        if (_channel.Writer.TryWrite(samples.ToArray()))
        {
            return true;
        }

        Interlocked.Increment(ref _droppedBlocks);
        return false;
    }

    /// <summary>Reads the oldest waiting block.</summary>
    /// <param name="samples">The block, or <see langword="null"/> when none is waiting.</param>
    /// <returns>True when a block was read.</returns>
    public bool TryRead(out float[]? samples) => _channel.Reader.TryRead(out samples);

    /// <summary>Waits until a block is available or the ring is closed.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>True when a block may be read; false when the ring is drained and closed.</returns>
    public ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
        _channel.Reader.WaitToReadAsync(cancellationToken);

    /// <summary>
    /// Closes the ring to further writes. Blocks already waiting stay readable, so a
    /// stopping worker drains what it was given.
    /// </summary>
    public void Complete() => _channel.Writer.TryComplete();
}
