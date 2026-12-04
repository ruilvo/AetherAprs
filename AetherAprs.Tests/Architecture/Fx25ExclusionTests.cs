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
/// FX.25 needs the app to own the modulator, and a KISS port never does: it hands AX.25 frames
/// to a TNC, and the TNC decides its own framing (ADR-0014). The exclusion is therefore
/// structural, not a branch — the KISS modem has no FX.25 symbol to call, so no setting, no
/// later refactor and no well-meaning "just wrap it here" can put an FX.25 envelope into a
/// KISS payload, where the TNC would transmit those bytes as a corrupt plain frame.
/// </summary>
/// <remarks>
/// The scan runs over production source text with comments and string literals blanked, the
/// same way the rest of the architecture suite does: prose that names FX.25 in a comment is
/// documentation of the exclusion, and a message string that happens to say the letters is not
/// a dependency. What must not appear is an executable symbol — a type name, a namespace, a
/// member call.
/// </remarks>
public sealed class Fx25ExclusionTests
{
    /// <summary>The one directory whose files must never name FX.25 in code.</summary>
    private const string KissModemDirectory = "AetherAprs/Modems/Kiss/";

    private static readonly Regex Fx25SymbolPattern = new(
        @"(?<![0-9A-Za-z_])(Fx25|Fx25Settings|Fx25Encoder|Fx25Decoder|Fx25BlockSize|Fx25CorrelationTag)(?![0-9A-Za-z_])",
        RegexOptions.CultureInvariant);

    [Fact]
    public void AKissModem_DoesNotReferenceFx25()
    {
        IReadOnlyList<string> violations = FindViolations(SourceScanner.ReadProductionSources());

        Assert.True(
            violations.Count == 0,
            "A KISS modem must not reference FX.25: the TNC owns framing, so an FX.25 envelope "
                + "in a KISS payload transmits as a corrupt plain frame (ADR-0014). Names found in:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void TheScan_BitesOnAReintroducedFx25Call()
    {
        // A guard the guard: if someone adds FX.25 to the KISS modem, this test must fail.
        ScannedSource reintroduced = new(
            "AetherAprs/Modems/Kiss/KissModem.cs",
            "internal sealed class KissModem\n{\n    private readonly Fx25Settings _fx25;\n}\n");

        IReadOnlyList<string> violations = FindViolations([reintroduced]);

        string violation = Assert.Single(violations);
        Assert.Contains("KissModem.cs:3", violation, StringComparison.Ordinal);
        Assert.Contains("Fx25Settings", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void TheScan_IgnoresProseThatDocumentsTheExclusion()
    {
        // A comment that explains why KISS has no FX.25 is the documentation ADR-0014 asks for,
        // not a dependency, so the scan must not reject it.
        ScannedSource documented = new(
            "AetherAprs/Modems/Kiss/KissModem.cs",
            "internal sealed class KissModem\n{\n"
                + "    // FX.25 lives below KISS, inside the TNC's own modem.\n"
                + "    public const string Note = \"FX.25 is not available over KISS\";\n"
                + "}\n");

        Assert.Empty(FindViolations([documented]));
    }

    private static IReadOnlyList<string> FindViolations(IReadOnlyList<ScannedSource> sources)
    {
        List<string> violations = [];
        foreach (ScannedSource source in sources)
        {
            if (!source.RelativePath.StartsWith(KissModemDirectory, StringComparison.Ordinal))
            {
                continue;
            }

            string stripped = SourceTextStripper.StripCommentsAndLiterals(source.Text);
            foreach (Match match in Fx25SymbolPattern.Matches(stripped))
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
                    $"{source.RelativePath}:{line} references {match.Value}."));
            }
        }

        return violations;
    }
}
