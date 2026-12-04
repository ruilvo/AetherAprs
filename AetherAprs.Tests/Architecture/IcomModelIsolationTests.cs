// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// ADR-0021 rule 1: the Icom control core never names a model. Model identity belongs
/// to a descriptor row, so a per-model fact cannot become an <c>if</c> that CI cannot
/// test.
/// </summary>
/// <remarks>
/// The scan runs over production source text with comments and string literals
/// blanked, exactly like <see cref="ModemConstantTests"/>: prose that names a radio is
/// documentation, and a model name in executable code is a second home for a fact the
/// catalog already holds.
/// </remarks>
public sealed class IcomModelIsolationTests
{
    /// <summary>The folder the control core lives in.</summary>
    private const string CoreDirectory = "AetherAprs/Modems/Icom/";

    /// <summary>The one file allowed to name a model.</summary>
    private const string DescriptorCatalog = "AetherAprs/Modems/Icom/IcomModelCatalog.cs";

    /// <summary>The model identifiers the catalog ships, as they appear in code.</summary>
    private static readonly string[] ModelNames = ["IC-705", "IC705"];

    [Fact]
    public void NoModelName_SurvivesOutsideTheDescriptorCatalog()
    {
        IReadOnlyList<string> violations = FindViolations(SourceScanner.ReadProductionSources());

        Assert.True(
            violations.Count == 0,
            "A model's identity belongs in " + DescriptorCatalog + ", not in the control core:" + Environment.NewLine
                + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void TheScan_BitesOnAReintroducedModelName()
    {
        ScannedSource reintroduced = new(
            "AetherAprs/Modems/Icom/IcomSession.cs",
            "internal static class IcomSessionFacts\n{\n    public const string Model = \"IC-705\";\n}\n");

        string violation = Assert.Single(FindViolations([reintroduced]));
        Assert.Contains("IC-705", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void TheScan_IgnoresProseThatNamesAModel()
    {
        ScannedSource documented = new(
            "AetherAprs/Modems/Icom/IcomSession.cs",
            "/// <summary>The IC-705 over its network link.</summary>\n"
                + "internal static class Documented\n{\n    public const int Field = 1;\n}\n");

        Assert.Empty(FindViolations([documented]));
    }

    private static IReadOnlyList<string> FindViolations(IReadOnlyList<ScannedSource> sources)
    {
        List<string> violations = [];
        foreach (ScannedSource source in sources)
        {
            if (!source.RelativePath.StartsWith(CoreDirectory, StringComparison.Ordinal)
                || string.Equals(source.RelativePath, DescriptorCatalog, StringComparison.Ordinal))
            {
                continue;
            }

            string code = ArchitectureBoundaryScanner.StripComments(source.Text);
            foreach (string model in ModelNames)
            {
                if (code.Contains(model, StringComparison.Ordinal))
                {
                    violations.Add($"{source.RelativePath} names the model '{model}'.");
                }
            }
        }

        return violations;
    }
}
