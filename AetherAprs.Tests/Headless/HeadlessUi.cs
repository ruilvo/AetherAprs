// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using Avalonia.Headless;
using Avalonia.Threading;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Runs test bodies on the one Avalonia UI thread of a headless session. Avalonia allows a
/// single application per process, so the session is shared by every UI test.
/// </summary>
public static class HeadlessUi
{
    private static readonly Lazy<HeadlessUnitTestSession> Session =
        new(() => HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp)));

    public static Task RunAsync(Action body, CancellationToken cancellationToken) =>
        Session.Value.Dispatch(body, cancellationToken);

    /// <summary>
    /// Runs an asynchronous test body on the headless UI thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Calling <c>Dispatch(Func&lt;Task&gt;)</c> matches <c>Dispatch&lt;Task&gt;(Func&lt;Task&gt;)</c>,
    /// which wraps the body in <c>Task.FromResult(action())</c> and returns immediately — the
    /// outer task completes synchronously with the inner async task as its value, and <c>PushFrame</c>
    /// is never called, so dispatcher continuations (from awaits in the body) are never processed.
    /// </para>
    /// <para>
    /// Wrapping as <c>Func&lt;Task&lt;int&gt;&gt;</c> matches the correct overload
    /// <c>Dispatch&lt;int&gt;(Func&lt;Task&lt;int&gt;&gt;)</c>, which calls <c>PushFrame</c> and
    /// runs the dispatcher loop until the body completes, so every await continuation inside the
    /// body is processed correctly.
    /// </para>
    /// </remarks>
    public static Task RunAsync(Func<Task> body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);

        // Wrap as Func<Task<int>> to hit the Dispatch<TResult>(Func<Task<TResult>>) overload,
        // which pushes a dispatcher frame and processes continuations until the body finishes.
        return Session.Value.Dispatch<int>(
            async () =>
            {
                await body().ConfigureAwait(false);
                return 0;
            },
            cancellationToken)
            .ContinueWith(
                _ => Settle(), // Drain any residual continuations post-disposal
                TaskContinuationOptions.ExecuteSynchronously);
    }

    /// <summary>Lets queued layout and render work finish.</summary>
    public static void Settle() => Dispatcher.UIThread.RunJobs();
}
