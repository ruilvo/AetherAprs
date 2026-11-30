// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Pins the thread view code runs on. A view's <c>async void</c> handler starts on the
/// UI thread, and what it does after an await — applying a dialog result, closing an
/// overlay, raising a property change a bound control reads — only works on that same
/// thread. Resuming on the pool instead throws the dispatcher's access check at the
/// next binding touch, which crashes the app after the user's action has already been
/// performed and gives no clue which await caused it.
/// </summary>
public sealed class ViewThreadAffinityTests
{
    private const string OffThreadContinuation = "ConfigureAwait(false)";

    private const string ViewRoot = "AetherAprs/Views/";

    [Fact]
    public void Views_DoNotResumeOffTheUiThread()
    {
        List<string> violations =
        [
            .. SourceScanner.ReadProductionSources()
                .Where(source => source.RelativePath.StartsWith(ViewRoot, StringComparison.Ordinal))
                .SelectMany(FindOffThreadContinuations)
        ];

        Assert.True(
            violations.Count == 0,
            "View code must stay on the thread that opened it; use ConfigureAwait(true) or omit it:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Detector_FindsAnOffThreadContinuation()
    {
        ScannedSource source = new(
            "AetherAprs/Views/Components/ExampleComponent.axaml.cs",
            "await DialogHost.Show(view, \"MainDialogHost\").ConfigureAwait(false);");

        Assert.Single(FindOffThreadContinuations(source));
    }

    [Fact]
    public void Detector_AllowsTheUiThreadContinuation()
    {
        ScannedSource source = new(
            "AetherAprs/Views/Components/ExampleComponent.axaml.cs",
            "await DialogHost.Show(view, \"MainDialogHost\").ConfigureAwait(true);");

        Assert.Empty(FindOffThreadContinuations(source));
    }

    private static IReadOnlyList<string> FindOffThreadContinuations(ScannedSource source) =>
        [.. source.Text
            .Split('\n')
            .Select((line, index) => (line, index))
            .Where(entry => entry.line.Contains(OffThreadContinuation, StringComparison.Ordinal))
            .Select(entry => $"{source.RelativePath}:{entry.index + 1}: {entry.line.Trim()}")];
}
