// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// A mode is data, not a branch (ADR-0007). The baud rate and the two tone
/// frequencies of a mode live in the descriptor table and nowhere else, so the
/// modem code cannot tell one mode from another by looking at a literal.
/// </summary>
/// <remarks>
/// The scan runs over production source text with comments and string literals
/// blanked, exactly like the rest of the architecture suite: prose that names a
/// mode is documentation, and a literal in executable code is a second home for a
/// fact that already has one.
/// </remarks>
public sealed class ModemConstantTests
{
    private const string ModemsDirectory = "AetherAprs/Modems/";

    /// <summary>The one file allowed to name a mode's numbers.</summary>
    private const string DescriptorTable = "AetherAprs/Modems/ModemProfiles.cs";

    private static readonly string[] ModeLiterals = ["1200", "2200", "1600", "1800", "9600"];

    private static readonly Regex ModeLiteralPattern = new(
        $@"(?<![0-9A-Za-z_.])({string.Join('|', ModeLiterals)})(?![0-9A-Za-z_.])",
        RegexOptions.CultureInvariant);

    [Fact]
    public void NoModeLiteral_SurvivesOutsideTheDescriptorTable()
    {
        IReadOnlyList<string> violations = FindViolations(SourceScanner.ReadProductionSources());

        Assert.True(
            violations.Count == 0,
            "A mode's numbers belong in " + DescriptorTable + ", not in the modem:" + Environment.NewLine
                + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void TheScan_BitesOnAReintroducedLiteral()
    {
        ScannedSource reintroduced = new(
            "AetherAprs/Modems/Afsk/Bell202Then.cs",
            "internal static class Bell202Then\n{\n    public const int Baud = 1200;\n}\n");

        IReadOnlyList<string> violations = FindViolations([reintroduced]);

        string violation = Assert.Single(violations);
        Assert.Contains("Bell202Then.cs:3", violation, StringComparison.Ordinal);
        Assert.Contains("1200", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void TheScan_IgnoresProseThatNamesAMode()
    {
        ScannedSource documented = new(
            "AetherAprs/Modems/Afsk/Documented.cs",
            "/// <summary>Bell 202 at 1200 baud.</summary>\n"
                + "internal static class Documented\n{\n"
                + "    public const string Mode = \"1200 baud\";\n"
                + "}\n");

        Assert.Empty(FindViolations([documented]));
    }

    private static IReadOnlyList<string> FindViolations(IReadOnlyList<ScannedSource> sources)
    {
        List<string> violations = [];
        foreach (ScannedSource source in sources)
        {
            if (!source.RelativePath.StartsWith(ModemsDirectory, StringComparison.Ordinal)
                || string.Equals(source.RelativePath, DescriptorTable, StringComparison.Ordinal))
            {
                continue;
            }

            string stripped = SourceTextStripper.StripCommentsAndLiterals(source.Text);
            foreach (Match match in ModeLiteralPattern.Matches(stripped))
            {
                int line = 1;
                for (int index = 0; index < match.Index; index++)
                {
                    if (stripped[index] == '\n')
                    {
                        line++;
                    }
                }

                violations.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{source.RelativePath}:{line} names the mode literal {match.Value}."));
            }
        }

        return violations;
    }
}
