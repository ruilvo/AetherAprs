// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.Services.Startup;

/// <summary>
/// The prompt gate that a host opens itself.
/// </summary>
/// <remarks>
/// The gate starts closed. A platform head opens it whenever its foreground window can
/// host a dialog, and the composition root resolves the same instance so the launch
/// burst waits for the window that platform will actually use.
/// </remarks>
public sealed class HostPermissionPromptGate : IPermissionPromptGate, IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<TaskCompletionSource> _waiters = [];
    private bool _open;
    private bool _disposed;

    /// <inheritdoc />
    /// <remarks>
    /// Every waiter is released by the opening that follows it, and one that arrives
    /// after the gate is already open uses that opening. A burst that asked nothing and
    /// needs the next window therefore never races the window that already came and went.
    /// </remarks>
    public Task WaitAsync(CancellationToken cancellationToken = default)
    {
        TaskCompletionSource waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            if (_open)
            {
                // The opening is consumed: the next wait needs a new one.
                _open = false;
                waiter.SetResult();
            }
            else if (!_disposed)
            {
                _waiters.Add(waiter);
            }
        }

        return waiter.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Allows the launch burst to ask the operator.
    /// </summary>
    public void Open()
    {
        TaskCompletionSource[] waiting = TakeWaiters(teardown: false);
        foreach (TaskCompletionSource waiter in waiting)
        {
            waiter.TrySetResult();
        }
    }

    /// <summary>
    /// Releases every waiting burst, so shutdown never leaves one waiting for a window
    /// that will not come.
    /// </summary>
    public void Dispose()
    {
        TaskCompletionSource[] waiting = TakeWaiters(teardown: true);
        foreach (TaskCompletionSource waiter in waiting)
        {
            waiter.TrySetResult();
        }
    }

    private TaskCompletionSource[] TakeWaiters(bool teardown)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return [];
            }

            _disposed = teardown;
            if (!teardown)
            {
                _open = true;
            }

            TaskCompletionSource[] waiting = [.. _waiters];
            _waiters.Clear();
            return waiting;
        }
    }
}
