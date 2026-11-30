// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Pins the thread UI code runs on. A handler or a command starts on the UI thread, and
/// what it does after an await — applying a dialog result, closing an overlay, setting a
/// property a bound control reads, notifying a button that its command can run — only
/// works on that same thread. Resuming on the pool instead throws the dispatcher's access
/// check at the next binding touch, which crashes the app after the user's action has
/// already been performed and gives no clue which await caused it.
/// </summary>
/// <remarks>
/// View models are UI code: they hold the bound state of a page, so a continuation that
/// resumes on the pool turns every property it sets into the same crash. The rule is
/// therefore enforced for both folders, and the behavioral half of the rule is covered by
/// the per-view-model tests that drive commands whose services complete on the pool.
/// </remarks>
public sealed class UiThreadAffinityTests
{
    private const string OffThreadContinuation = "ConfigureAwait(false)";

    private static readonly string[] UiRoots =
    [
        "AetherAprs/Views/",
        "AetherAprs/ViewModels/",
    ];

    [Fact]
    public void ViewsAndViewModels_DoNotResumeOffTheUiThread()
    {
        List<string> violations =
        [
            .. SourceScanner.ReadProductionSources()
                .Where(IsUiSource)
                .SelectMany(FindOffThreadContinuations)
        ];

        Assert.True(
            violations.Count == 0,
            "UI code must stay on the thread that started it; use ConfigureAwait(true) or omit it:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("AetherAprs/Views/Components/ExampleComponent.axaml.cs")]
    [InlineData("AetherAprs/ViewModels/Pages/ExampleViewModel.cs")]
    public void Detector_FindsAnOffThreadContinuation(string path)
    {
        ScannedSource source = new(path, "await _service.RunAsync().ConfigureAwait(false);");

        Assert.Single(FindOffThreadContinuations(source));
    }

    [Fact]
    public void Detector_AllowsTheUiThreadContinuation()
    {
        ScannedSource source = new(
            "AetherAprs/ViewModels/Pages/ExampleViewModel.cs",
            "await _service.RunAsync().ConfigureAwait(true);");

        Assert.Empty(FindOffThreadContinuations(source));
    }

    private static bool IsUiSource(ScannedSource source) =>
        UiRoots.Any(root => source.RelativePath.StartsWith(root, StringComparison.Ordinal));

    private static IReadOnlyList<string> FindOffThreadContinuations(ScannedSource source) =>
        [.. source.Text
            .Split('\n')
            .Select((line, index) => (line, index))
            .Where(entry => entry.line.Contains(OffThreadContinuation, StringComparison.Ordinal))
            .Select(entry => $"{source.RelativePath}:{entry.index + 1}: {entry.line.Trim()}")];
}
