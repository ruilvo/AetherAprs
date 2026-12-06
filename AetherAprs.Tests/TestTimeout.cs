// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Tests;

/// <summary>
/// Shared time limits for test waits, so a stalled subject fails the test
/// instead of hanging the whole run.
/// </summary>
public static class TestTimeouts
{
    public static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A wait that polls for a background continuation to land.
    /// </summary>
    /// <remarks>
    /// <see cref="TestTimeout"/> is the right budget for asserting that work already
    /// finished. A poll loop is different: it spends its deadline in wall-clock time
    /// while a shared CI runner can be several times slower than a developer machine, so
    /// a test that passed locally fails on the tag run with no code change. Polling
    /// waits get a wider budget, so load changes the duration rather than the outcome.
    /// </remarks>
    public static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(30);
}
