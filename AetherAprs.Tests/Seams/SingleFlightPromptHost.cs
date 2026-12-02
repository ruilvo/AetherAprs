// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using AetherAprs.Services.Platform;

namespace AetherAprs.Tests.Seams;

/// <summary>
/// A prompt host that fails if a second prompt is shown before the first is
/// answered, and records every prompt it is asked to show.
/// </summary>
internal sealed class SingleFlightPromptHost : IPermissionPromptHost
{
    private readonly Channel<(PermissionKind Kind, int RequestId)> _shown =
        Channel.CreateUnbounded<(PermissionKind Kind, int RequestId)>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private int _outstanding;
    private int _showCount;

    /// <summary>Gets the number of prompts shown.</summary>
    public int ShowCount => Volatile.Read(ref _showCount);

    /// <summary>Gets the overlap message when a second prompt was shown, if any.</summary>
    public string? Violation { get; private set; }

    /// <inheritdoc/>
    public void Show(PermissionKind kind, int requestId)
    {
        if (Interlocked.Increment(ref _outstanding) != 1)
        {
            Violation =
                "A second permission prompt was shown while the first was outstanding: "
                + "a prompting path bypassed PermissionRequestQueue.";
            throw new InvalidOperationException(Violation);
        }

        Interlocked.Increment(ref _showCount);
        if (!_shown.Writer.TryWrite((kind, requestId)))
        {
            throw new InvalidOperationException("The prompt record could not be written.");
        }
    }

    /// <summary>Records that the outstanding prompt has been answered.</summary>
    public void Complete() => Interlocked.Decrement(ref _outstanding);

    /// <summary>Waits for the next prompt the host is asked to show.</summary>
    public async Task<(PermissionKind Kind, int RequestId)> NextShownAsync()
    {
        using CancellationTokenSource timeout = new(TestTimeouts.TestTimeout);
        return await _shown.Reader.ReadAsync(timeout.Token);
    }
}
