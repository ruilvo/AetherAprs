// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Proves the Phase 0 rules (A020 to A030) bite: each case feeds a fabricated
/// source containing the forbidden construct and expects the rule id back, and
/// the last case asserts the shipped tree satisfies all of them.
/// </summary>
public sealed class ArchitectureBoundaryScannerPhase0Tests
{
    [Fact]
    public void A020_PortDiscriminatorLiteralOutsideTheMapper_IsRejected() =>
        Assert.Contains(Scan("AetherAprs/Services/Ports/PortService.cs", "string kind = \"kiss\";"),
            violation => violation.RuleId == "A020");

    [Fact]
    public void A021_StringKeyedDictionaryAtABoundary_IsRejected() =>
        Assert.Contains(Scan("AetherAprs/Services/Ports/PortService.cs", "IReadOnlyDictionary<string, string> names;"),
            violation => violation.RuleId == "A021");

    [Fact]
    public void A022_RuntimeTypeDispatch_IsRejected() =>
        Assert.Contains(Scan("AetherAprs/Services/Ports/PortService.cs", "dynamic value = settings;"),
            violation => violation.RuleId == "A022");

    [Fact]
    public void A023_CatchAllExceptionHandling_IsRejected() =>
        Assert.Contains(Scan("AetherAprs/Services/Ports/NewAdapter.cs", "try { } catch (Exception) { }"),
            violation => violation.RuleId == "A023");

    [Fact]
    public void A024_FileOverTheLineBudget_IsRejected()
    {
        string body = string.Join('\n', Enumerable.Repeat("// filler", 700));

        Assert.Contains(Scan("AetherAprs/Services/Ports/PortService.cs", body),
            violation => violation.RuleId == "A024");
    }

    [Fact]
    public void A025_ActivityLocatorRead_IsRejected() =>
        Assert.Contains(Scan("AetherAprs.Android/Services/Platform/OtherService.cs", "MainActivity.Instance?.Finish();"),
            violation => violation.RuleId == "A025");

    [Fact]
    public void A026_PermissionRequestOutsideThePromptHost_IsRejected() =>
        Assert.Contains(Scan("AetherAprs.Android/Services/Platform/OtherService.cs", "RequestPermissions([], 7);"),
            violation => violation.RuleId == "A026");

    [Fact]
    public void A027_AsyncVoidOutsideAView_IsRejected() =>
        Assert.Contains(Scan("AetherAprs/Services/Ports/PortService.cs", "private async void OnTick() { }"),
            violation => violation.RuleId == "A027");

    [Fact]
    public void A028_SyncOverAsync_IsRejected() =>
        Assert.Contains(Scan("AetherAprs/Services/Ports/PortService.cs", "task.GetAwaiter().GetResult();"),
            violation => violation.RuleId == "A028");

    [Fact]
    public void A029_RawPageScroller_IsRejected() =>
        Assert.Contains(
            ScanPresentation("AetherAprs/Views/Pages/ExamplePage.axaml",
                "<ScrollViewer Classes=\"PageContent\"></ScrollViewer>"),
            violation => violation.RuleId == "A029");

    [Fact]
    public void A030_ConverterDeclaredInAPage_IsRejected() =>
        Assert.Contains(
            ScanPresentation("AetherAprs/Views/Pages/ExamplePage.axaml",
                "<UserControl.Resources><ui:EnumToBoolConverter /></UserControl.Resources>"),
            violation => violation.RuleId == "A030");

    [Fact]
    public void ProductionTree_SatisfiesEveryPhase0Rule()
    {
        string[] phase0Ids = ["A020", "A021", "A022", "A023", "A024", "A025", "A026", "A027", "A028"];

        IReadOnlyList<ArchitectureViolation> sourceViolations =
        [
            .. ArchitectureBoundaryScanner.Scan().Where(violation => phase0Ids.Contains(violation.RuleId, StringComparer.Ordinal)),
        ];

        IReadOnlyList<ArchitectureViolation> presentationViolations =
            ArchitectureBoundaryScanner.ScanPresentationSurface(ArchitectureBoundaryScanner.ReadPresentationSources());

        Assert.True(
            sourceViolations.Count == 0,
            "Phase 0 source rules found unowned violations:" + Environment.NewLine
                + string.Join(Environment.NewLine, sourceViolations.Select(violation => violation.ToString())));

        Assert.True(
            presentationViolations.Count == 0,
            "Phase 0 presentation rules found unowned violations:" + Environment.NewLine
                + string.Join(Environment.NewLine, presentationViolations.Select(violation => violation.ToString())));
    }

    private static IReadOnlyList<ArchitectureViolation> Scan(string path, string body) =>
        ArchitectureBoundaryScanner.Scan(
            [new ScannedSource(path, "namespace Example;" + Environment.NewLine + body)]);

    private static IReadOnlyList<ArchitectureViolation> ScanPresentation(string path, string body) =>
        ArchitectureBoundaryScanner.ScanPresentationSurface([new ScannedSource(path, body)]);
}
