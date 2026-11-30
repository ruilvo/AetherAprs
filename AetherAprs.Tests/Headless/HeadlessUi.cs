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

    public static Task RunAsync(Func<Task> body, CancellationToken cancellationToken) =>
        Session.Value.Dispatch(body, cancellationToken);

    /// <summary>Lets queued layout and render work finish.</summary>
    public static void Settle() => Dispatcher.UIThread.RunJobs();
}
