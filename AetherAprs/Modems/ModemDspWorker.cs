// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.Modems;

/// <summary>
/// Decodes the blocks a capture device produced, on its own loop, so the device
/// callback only ever copies samples into a ring (ADR-0011).
/// </summary>
/// <remarks>
/// The worker owns its loop: <see cref="StopAsync"/> closes the ring, drains what is
/// already queued and only then reports that it stopped. Nothing is left running, and
/// nothing queued is discarded, when a port closes.
/// </remarks>
public sealed class ModemDspWorker : IAsyncDisposable
{
    private readonly SampleRing _ring;
    private readonly Action<float[]> _processBlock;
    private readonly Lock _gate = new();
    private Task? _worker;
    private Task? _stop;

    /// <summary>Initializes a new instance of <see cref="ModemDspWorker"/>.</summary>
    /// <param name="ring">The ring this worker drains. Must not be null.</param>
    /// <param name="processBlock">
    /// Decodes one block. The caller converts its own failures to a domain result; a
    /// delegate that throws ends the loop and the failure surfaces at stop.
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
    public ModemDspWorker(SampleRing ring, Action<float[]> processBlock)
    {
        ArgumentNullException.ThrowIfNull(ring);
        ArgumentNullException.ThrowIfNull(processBlock);

        _ring = ring;
        _processBlock = processBlock;
    }

    /// <summary>Gets how many blocks the ring discarded because this worker fell behind.</summary>
    public long DroppedBlocks => _ring.DroppedBlocks;

    /// <summary>Starts the decode loop. Calling it twice starts one loop.</summary>
    public void Start()
    {
        lock (_gate)
        {
            _worker ??= Task.Run(ProcessAsync, CancellationToken.None);
        }
    }

    /// <summary>
    /// Stops accepting blocks, drains the queued ones and waits for the loop to finish.
    /// </summary>
    /// <returns>A task that completes when the loop has finished.</returns>
    public Task StopAsync()
    {
        lock (_gate)
        {
            return _stop ??= FinishAsync(_worker ?? Task.CompletedTask);
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task FinishAsync(Task worker)
    {
        _ring.Complete();
        await worker.ConfigureAwait(false);
    }

    private async Task ProcessAsync()
    {
        while (await _ring.WaitToReadAsync().ConfigureAwait(false))
        {
            while (_ring.TryRead(out float[]? block))
            {
                if (block is not null)
                {
                    _processBlock(block);
                }
            }
        }
    }
}
