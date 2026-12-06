// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

using Xunit;

namespace AetherAprs.Tests.Helpers;

/// <summary>
/// Stands in for the UI thread of a device: a continuation that asks to resume on the
/// captured context is queued instead of running wherever the work happened to finish, so
/// the test decides which thread it runs on. A view model that resumes off the pool is
/// then caught here rather than on a phone as a crash.
/// </summary>
public sealed class UiThreadPump : SynchronizationContext, IDisposable
{
    /// <summary>
    /// How long <see cref="Drain"/> waits for the work to finish.
    /// </summary>
    /// <remarks>
    /// The pump's job is to decide which thread a continuation resumes on, not to
    /// enforce a performance budget. A five-second deadline was tight enough that a
    /// loaded CI runner timed the drain out while the same test passed locally in
    /// milliseconds, so this uses the shared polling budget and leaves the work's own
    /// timeout to the test that owns it.
    /// </remarks>
    private static readonly TimeSpan DrainTimeout = TestTimeouts.PollTimeout;

    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
    private readonly SynchronizationContext? _previous;

    private UiThreadPump(SynchronizationContext? previous) => _previous = previous;

    /// <summary>The thread that installed the pump, i.e. the UI thread of the test.</summary>
    public int ThreadId { get; } = Environment.CurrentManagedThreadId;

    /// <summary>
    /// Makes the calling thread the UI thread for the duration of the test, so an
    /// <c>await</c> captures it the way it captures the dispatcher on a device.
    /// </summary>
    public static UiThreadPump Install()
    {
        UiThreadPump pump = new(SynchronizationContext.Current);
        SynchronizationContext.SetSynchronizationContext(pump);
        return pump;
    }

    public override void Post(SendOrPostCallback d, object? state) => _pending.Enqueue((d, state));

    /// <summary>Runs the continuations queued for the UI thread.</summary>
    public void RunPending()
    {
        while (_pending.TryDequeue(out (SendOrPostCallback Callback, object? State) entry))
        {
            entry.Callback(entry.State);
        }
    }

    /// <summary>
    /// Runs the work to completion, pumping the UI thread while it waits. The work must
    /// already be started; this only decides the thread its continuations resume on.
    /// </summary>
    public void Drain(Task task)
    {
        DateTime deadline = DateTime.UtcNow + DrainTimeout;
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail("Timed out waiting for the work to finish.");
            }

            RunPending();
            Thread.Sleep(1);
        }

        RunPending();
    }

    public void Dispose() => SynchronizationContext.SetSynchronizationContext(_previous);
}
