// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Keeps <c>docs/adr/</c> a record of decisions rather than a pile of documents. ADR-0001
/// fixes what a decision looks like: a numbered kebab-case file, the MADR sections in
/// order, a status drawn from a closed vocabulary, and a row in the roadmap index that
/// repeats the title the file itself states.
/// </summary>
/// <remarks>
/// These rules are asserted against the shipped files for the same reason the boundary
/// suite asserts against the shipped source: a convention nobody checks is a convention
/// that decays. ADR-0001 makes the ADR authoritative and the roadmap the document that
/// gets corrected, so the index is compared to the file and never the other way round.
/// Every rule is a pure function of a corpus directory, so the same check that guards the
/// real tree can be shown to reject a synthetic one.
/// </remarks>
public sealed partial class AdrCorpusTests
{
    private static readonly string RepositoryRoot = SourceScanner.FindRepositoryRoot();

    private static readonly string[] RequiredSections =
    [
        "Status",
        "Context",
        "Decision",
        "Alternatives considered",
        "Consequences",
        "Revisit if",
    ];

    /// <summary>The documents outside <c>docs/</c> that cite the same decisions.</summary>
    private static readonly string[] ScannedDocuments = ["README.md", "AGENTS.md"];

    /// <summary>
    /// The header every ADR must carry, split so that this file does not itself contain the
    /// tag: REUSE reads every occurrence of it anywhere in a file, so writing the header
    /// out in full here would make this test file look like it declared a second licence.
    /// </summary>
    private const string LicenseTag = "SPDX-License" + "-Identifier: ";

    private const string DocumentationLicense = "CC-BY-SA-4.0";

    private const string License = LicenseTag + DocumentationLicense;

    [Fact]
    public void AdrFileNames_UseFourDigitsAndKebabCase()
    {
        AssertNoProblems(FindFileNameProblems(RepositoryRoot));
    }

    [Fact]
    public void AdrNumbers_AreUniqueAndContiguousFromOne()
    {
        AssertNoProblems(FindNumberingProblems(RepositoryRoot));
    }

    [Fact]
    public void EveryAdr_OpensWithTheNumberedHeadingThatNamesItsFile()
    {
        AssertNoProblems(FindHeadingProblems(RepositoryRoot));
    }

    [Fact]
    public void EveryAdr_KeepsTheMadrSectionsInOrderAndNonEmpty()
    {
        AssertNoProblems(FindSectionProblems(RepositoryRoot));
    }

    [Fact]
    public void EveryAdr_StatesAStatusFromTheClosedVocabulary()
    {
        AssertNoProblems(FindStatusProblems(RepositoryRoot));
    }

    [Fact]
    public void ASupersededAdr_NamesAnAdrThatExists()
    {
        AssertNoProblems(FindSupersessionProblems(RepositoryRoot));
    }

    [Fact]
    public void EveryAdr_CarriesItsOwnLicenseHeader()
    {
        AssertNoProblems(FindLicenseProblems(RepositoryRoot));
    }

    [Fact]
    public void EveryAdr_UsesLfLineEndingsAndEndsWithANewline()
    {
        AssertNoProblems(FindLineEndingProblems(RepositoryRoot));
    }

    [Fact]
    public void TheRoadmapIndex_ListsEveryAdrWithTheTitleTheFileCarries()
    {
        AssertNoProblems(FindIndexProblems(RepositoryRoot));
    }

    [Fact]
    public void TheRoadmapIndex_ContainsNoEntryWithoutAnAdr()
    {
        AssertNoProblems(FindOrphanIndexEntryProblems(RepositoryRoot));
    }

    [Fact]
    public void TheRoadmapHeader_CountsTheAdrsTheCorpusHolds()
    {
        AssertNoProblems(FindDecisionsCountProblems(RepositoryRoot));
    }

    [Fact]
    public void EveryAdrReferenceInTheDocumentation_ResolvesToAFile()
    {
        AssertNoProblems(FindDanglingCitationProblems(RepositoryRoot));
    }

    [Fact]
    public void EveryRelativeLinkInTheDocumentation_Resolves()
    {
        AssertNoProblems(FindBrokenLinkProblems(RepositoryRoot));
    }

    [Fact]
    public void AnUnnumberedFile_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");

        Assert.NotEmpty(FindFileNameProblems(corpus.Root));
    }

    [Fact]
    public void ANumberGap_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.WriteAdr("0003-a-later-decision.md", "A later decision", "Accepted", "2026-11-30");

        Assert.NotEmpty(FindNumberingProblems(corpus.Root));
    }

    [Fact]
    public void AHeadingThatNamesADifferentNumber_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.WriteDocument(
            Path.Combine("docs", "adr", "0001-adopt-madr.md"),
            "# ADR-0002: Adopt MADR\n\n## Status\n\nAccepted \u2014 2026-11-29\n");

        Assert.NotEmpty(FindHeadingProblems(corpus.Root));
    }

    [Fact]
    public void AMissingSection_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29", omitted: "Revisit if");

        Assert.NotEmpty(FindSectionProblems(corpus.Root));
    }

    [Fact]
    public void ASectionOutOfOrder_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29", reorder: true);

        Assert.NotEmpty(FindSectionProblems(corpus.Root));
    }

    [Fact]
    public void AStatusOutsideTheVocabulary_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Probably fine", "2026-11-29");

        Assert.NotEmpty(FindStatusProblems(corpus.Root));
    }

    [Fact]
    public void AnAcceptedStatusWithoutADate_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted");

        Assert.NotEmpty(FindStatusProblems(corpus.Root));
    }

    [Fact]
    public void ASupersessionOfAMissingAdr_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Superseded by 0004", "2026-11-29");

        Assert.NotEmpty(FindSupersessionProblems(corpus.Root));
    }

    [Fact]
    public void AMissingLicenseHeader_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29", withLicense: false);

        Assert.NotEmpty(FindLicenseProblems(corpus.Root));
    }

    [Fact]
    public void ACarriageReturn_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.AppendToAdr("0001-adopt-madr.md", "A line with a carriage return.\r\n");

        Assert.NotEmpty(FindLineEndingProblems(corpus.Root));
    }

    [Fact]
    public void AMissingFinalNewline_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.TrimFinalNewline("0001-adopt-madr.md");

        Assert.NotEmpty(FindLineEndingProblems(corpus.Root));
    }

    [Fact]
    public void AnIndexTitleThatDisagreesWithTheAdr_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.WriteRoadmap([(1, "adopt-madr.md", "Something else entirely", "M1")]);

        Assert.NotEmpty(FindIndexProblems(corpus.Root));
    }

    [Fact]
    public void AnIndexEntryWithNoAdr_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.WriteRoadmap(
        [
            (1, "adopt-madr.md", "Adopt MADR", "M1"),
            (2, "0002-vanish.md", "A decision nobody wrote down", "M2"),
        ]);

        Assert.NotEmpty(FindOrphanIndexEntryProblems(corpus.Root));
    }

    [Fact]
    public void AnIndexMilestoneThatDoesNotExist_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.WriteRoadmap([(1, "adopt-madr.md", "Adopt MADR", "M9")]);

        Assert.NotEmpty(FindIndexProblems(corpus.Root));
    }

    [Fact]
    public void AStaleDecisionsCount_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.WriteRoadmap([(1, "adopt-madr.md", "Adopt MADR", "M1")], decisionsCount: 7);

        Assert.NotEmpty(FindDecisionsCountProblems(corpus.Root));
    }

    [Fact]
    public void ACitationOfAnAdrThatDoesNotExist_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.WriteDocument("README.md", "# Corpus\n\nSee ADR-0007 for the reason.\n");

        Assert.NotEmpty(FindDanglingCitationProblems(corpus.Root));
    }

    [Fact]
    public void ARelativeLinkToAMissingFile_IsRejected()
    {
        using CorpusFixture corpus = new();
        corpus.WriteAdr("0001-adopt-madr.md", "Adopt MADR", "Accepted", "2026-11-29");
        corpus.WriteDocument("README.md", "# Corpus\n\nSee [the roadmap](docs/roadmap-that-was-renamed.md).\n");

        Assert.NotEmpty(FindBrokenLinkProblems(corpus.Root));
    }

    private static void AssertNoProblems(IReadOnlyList<string> problems) =>
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

    private static IReadOnlyList<string> FindFileNameProblems(string root) =>
    [
        .. ReadAdrFiles(root)
            .Where(adr => !FileNamePattern().IsMatch(adr.FileName))
            .Select(adr => $"{adr.FileName} is not named NNNN-kebab-case-title.md."),
    ];

    private static IReadOnlyList<string> FindNumberingProblems(string root)
    {
        int[] numbers = [.. ReadAdrFiles(root).Select(adr => adr.Number).OrderBy(number => number)];

        // Numbering is append-only, so a gap is indistinguishable from a decision that was
        // quietly deleted, and a duplicate makes every citation of the number ambiguous.
        if (numbers.SequenceEqual([.. Enumerable.Range(1, numbers.Length)]))
        {
            return [];
        }

        return
        [
            "ADR numbers must run from 0001 without gaps or repeats, but the corpus holds: "
                + string.Join(", ", numbers.Select(Format)),
        ];
    }

    private static IReadOnlyList<string> FindHeadingProblems(string root) =>
    [
        .. ReadAdrFiles(root).SelectMany(adr =>
        {
            List<string> problems = [];

            if (!HeadingPattern().IsMatch(adr.Heading))
            {
                problems.Add($"{adr.FileName} must open with '# ADR-NNNN: <title>', but reads '{adr.Heading}'.");
            }
            else if (adr.HeadingNumber != adr.Number)
            {
                problems.Add($"{adr.FileName} is numbered {Format(adr.Number)} in its file name "
                    + $"and {Format(adr.HeadingNumber)} in its heading.");
            }

            if (string.IsNullOrWhiteSpace(adr.Title))
            {
                problems.Add($"{adr.FileName} has an empty title.");
            }

            return problems;
        }),
    ];

    private static IReadOnlyList<string> FindSectionProblems(string root)
    {
        string expected = string.Join("', '", RequiredSections);

        return
        [
            .. ReadAdrFiles(root).SelectMany(adr =>
            {
                List<string> problems = [];

                if (!adr.Sections.SequenceEqual(RequiredSections, StringComparer.Ordinal))
                {
                    problems.Add($"{adr.FileName} must keep the MADR sections '{expected}' in that order, "
                        + $"but has '{string.Join("', '", adr.Sections)}'.");
                }

                foreach (string section in RequiredSections)
                {
                    bool filled = adr.Bodies.TryGetValue(section, out string? body)
                        && !string.IsNullOrWhiteSpace(body);

                    if (!filled)
                    {
                        problems.Add($"{adr.FileName} leaves '{section}' empty, "
                            + "and a heading with nothing under it records nothing.");
                    }
                }

                return problems;
            }),
        ];
    }

    private static IReadOnlyList<string> FindStatusProblems(string root)
    {
        List<string> problems = [];

        foreach (AdrDocument adr in ReadAdrFiles(root))
        {
            Match status = StatusPattern().Match(adr.Status);

            if (!status.Success)
            {
                problems.Add($"{adr.FileName} states '{adr.Status}', which is not one of the statuses "
                    + "ADR-0001 allows: Proposed, Accepted, Rejected, Deprecated, Superseded by NNNN.");
                continue;
            }

            // A status without a date cannot be placed in the history of the decision,
            // except for a proposal, which is dated by its acceptance.
            bool proposed = string.Equals(status.Groups["kind"].Value, "Proposed", StringComparison.Ordinal);

            if (!proposed && !status.Groups["date"].Success)
            {
                problems.Add($"{adr.FileName} is '{adr.Status}' without a YYYY-MM-DD date.");
            }
        }

        return problems;
    }

    private static IReadOnlyList<string> FindSupersessionProblems(string root)
    {
        IReadOnlyList<AdrDocument> corpus = ReadAdrFiles(root);
        HashSet<int> numbers = [.. corpus.Select(adr => adr.Number)];
        List<string> problems = [];

        foreach (AdrDocument adr in corpus)
        {
            Match status = StatusPattern().Match(adr.Status);

            if (!status.Success || !status.Groups["target"].Success)
            {
                continue;
            }

            int target = int.Parse(status.Groups["target"].Value, CultureInfo.InvariantCulture);

            if (target == adr.Number)
            {
                problems.Add($"{adr.FileName} supersedes itself.");
            }
            else if (!numbers.Contains(target))
            {
                problems.Add($"{adr.FileName} is superseded by {Format(target)}, which does not exist, "
                    + "so the decision has no successor to read.");
            }
        }

        return problems;
    }

    private static IReadOnlyList<string> FindLicenseProblems(string root) =>
    [
        .. ReadAdrFiles(root)
            .Where(adr => !DeclaresLicenseAboveHeading(adr))
            .Select(adr => $"{adr.FileName} must carry the REUSE header ('{License}') above its heading, "
                + "the way every other documentation file in the repository does."),
    ];

    private static IReadOnlyList<string> FindLineEndingProblems(string root) =>
    [
        .. ReadAdrFiles(root).SelectMany(adr =>
        {
            List<string> problems = [];

            // A stray carriage return survives a merge unnoticed and shows up as a whole
            // line rewritten in the next diff.
            if (adr.Text.Contains('\r', StringComparison.Ordinal))
            {
                problems.Add($"{adr.FileName} contains a carriage return; .editorconfig asks for LF.");
            }

            if (!adr.Text.EndsWith('\n'))
            {
                problems.Add($"{adr.FileName} does not end with a newline, "
                    + "so the next change appends to the last line.");
            }

            return problems;
        }),
    ];

    private static IReadOnlyList<string> FindIndexProblems(string root)
    {
        IReadOnlyDictionary<int, IndexEntry> index = ReadRoadmapIndex(root);

        return
        [
            .. ReadAdrFiles(root).SelectMany(adr =>
            {
                if (!index.TryGetValue(adr.Number, out IndexEntry? entry))
                {
                    return
                    [
                        $"{adr.FileName} is not listed in the roadmap ADR index, "
                            + "so nobody reading the roadmap will find it.",
                    ];
                }

                List<string> problems = [];

                if (!string.Equals(entry.Link, $"adr/{adr.FileName}", StringComparison.Ordinal))
                {
                    problems.Add($"The roadmap index links {Format(adr.Number)} to '{entry.Link}', "
                        + $"but the file is docs/adr/{adr.FileName}.");
                }

                if (!string.Equals(entry.Title, adr.Title, StringComparison.Ordinal))
                {
                    problems.Add($"The roadmap index titles {Format(adr.Number)} '{entry.Title}' "
                        + $"while the ADR says '{adr.Title}'. "
                        + "ADR-0001 makes the ADR authoritative, so the roadmap is the one to fix.");
                }

                if (!MilestonePattern().IsMatch(entry.Milestone))
                {
                    problems.Add($"The roadmap index gives {Format(adr.Number)} the milestone '{entry.Milestone}', "
                        + "which is not a dash, 'All' or a comma-separated list of M1 to M7.");
                }

                return problems;
            }),
        ];
    }

    private static IReadOnlyList<string> FindOrphanIndexEntryProblems(string root)
    {
        HashSet<int> numbers = [.. ReadAdrFiles(root).Select(adr => adr.Number)];

        return
        [
            .. ReadRoadmapIndex(root)
                .Keys
                .Where(number => !numbers.Contains(number))
                .OrderBy(number => number)
                .Select(number => $"The roadmap ADR index lists {Format(number)}, "
                    + "which has no file in docs/adr."),
        ];
    }

    private static IReadOnlyList<string> FindDecisionsCountProblems(string root)
    {
        string[] lines = File.ReadAllLines(Path.Combine(root, "docs", "ROADMAP.md"));
        string? row = lines.FirstOrDefault(line => DecisionsRowPattern().IsMatch(line.Trim()));

        if (row is null)
        {
            return ["docs/ROADMAP.md no longer states how many decisions live in docs/adr/."];
        }

        int declared = int.Parse(
            DecisionsRowPattern().Match(row.Trim()).Groups["count"].Value,
            CultureInfo.InvariantCulture);

        int actual = ReadAdrFiles(root).Count;

        // The count is the roadmap's own summary of the corpus, so it is derived here
        // rather than trusted to be updated alongside a new ADR.
        return declared == actual
            ? []
            : [$"The roadmap header claims {declared} ADRs while docs/adr holds {actual}."];
    }

    private static IReadOnlyList<string> FindDanglingCitationProblems(string root)
    {
        HashSet<int> numbers = [.. ReadAdrFiles(root).Select(adr => adr.Number)];

        // "see ADR-0011" is the roadmap's way of moving the reasoning out of the milestone,
        // so a citation that resolves to nothing loses the reasoning entirely.
        return
        [
            .. GetDocumentationPaths(root).SelectMany(path => AdrReferencePattern()
                .Matches(File.ReadAllText(path))
                .Select(match => int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture))
                .Where(number => !numbers.Contains(number))
                .Select(number => $"{Path.GetFileName(path)} cites {Format(number)}, which does not exist.")),
        ];
    }

    private static IReadOnlyList<string> FindBrokenLinkProblems(string root) =>
    [
        .. GetDocumentationPaths(root).SelectMany(path => RelativeLinkPattern()
            .Matches(File.ReadAllText(path))
            .Select(match => match.Groups["target"].Value)
            .Where(target => !target.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            .Where(target => !target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            .Where(target => !target.StartsWith('#'))
            .Select(target => target.Split('#')[0])
            .Where(target => !Resolves(Path.GetDirectoryName(path)!, target))
            .Select(target => $"{Path.GetFileName(path)} links '{target}', which does not exist.")),
    ];

    /// <summary>
    /// True when a relative link reaches a file or a directory. A link to a directory is
    /// how a document points at a whole tree, so only a target that resolves to neither
    /// is broken.
    /// </summary>
    private static bool Resolves(string directory, string target)
    {
        string full = Path.GetFullPath(Path.Combine(directory, target));
        return File.Exists(full) || Directory.Exists(full);
    }

    private static bool DeclaresLicenseAboveHeading(AdrDocument adr)
    {
        int declared = adr.Text.IndexOf(License, StringComparison.Ordinal);
        return declared >= 0 && declared < adr.HeadingOffset;
    }

    private static IReadOnlyList<AdrDocument> ReadAdrFiles(string root)
    {
        string directory = Path.Combine(root, "docs", "adr");
        Assert.True(Directory.Exists(directory), $"The ADR directory is missing at {directory}.");

        string[] paths = [.. Directory.GetFiles(directory, "*.md").Order(StringComparer.Ordinal)];
        Assert.NotEmpty(paths);

        return [.. paths.Select(ParseAdr)];
    }

    private static AdrDocument ParseAdr(string path)
    {
        string fileName = Path.GetFileName(path);
        string text = File.ReadAllText(path);
        string[] lines = [.. text.Split('\n').Select(line => line.TrimEnd('\r'))];

        string heading = string.Empty;
        int headingOffset = -1;
        int offset = 0;
        List<(string Name, List<string> Lines)> sections = [];

        foreach (string line in lines)
        {
            if (heading.Length == 0 && line.StartsWith("# ", StringComparison.Ordinal))
            {
                heading = line;
                headingOffset = offset;
            }
            else if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                sections.Add((line[3..].Trim(), []));
            }
            else if (sections.Count > 0)
            {
                sections[^1].Lines.Add(line);
            }

            offset += line.Length + 1;
        }

        Match headingMatch = HeadingPattern().Match(heading);
        Match nameMatch = FileNamePattern().Match(fileName);

        Dictionary<string, string> bodies = new(StringComparer.Ordinal);
        foreach ((string name, List<string> bodyLines) in sections)
        {
            bodies[name] = string.Join('\n', bodyLines).Trim();
        }

        return new AdrDocument(
            fileName,
            text,
            heading,
            headingOffset,
            nameMatch.Success ? int.Parse(nameMatch.Groups["number"].Value, CultureInfo.InvariantCulture) : 0,
            headingMatch.Success ? int.Parse(headingMatch.Groups["number"].Value, CultureInfo.InvariantCulture) : 0,
            headingMatch.Success ? headingMatch.Groups["title"].Value.Trim() : string.Empty,
            FirstNonEmptyLine(bodies, "Status"),
            [.. sections.Select(section => section.Name)],
            bodies);
    }

    private static string FirstNonEmptyLine(IReadOnlyDictionary<string, string> bodies, string section)
    {
        if (!bodies.TryGetValue(section, out string? body))
        {
            return string.Empty;
        }

        return body
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0) ?? string.Empty;
    }

    private static IReadOnlyDictionary<int, IndexEntry> ReadRoadmapIndex(string root)
    {
        string path = Path.Combine(root, "docs", "ROADMAP.md");
        Assert.True(File.Exists(path), $"The roadmap is missing at {path}.");

        string[] lines = File.ReadAllLines(path);
        int start = Array.FindIndex(lines, line => IndexHeadingPattern().IsMatch(line));
        Assert.True(start >= 0, "docs/ROADMAP.md no longer has an '## N. ADR index' section.");

        Dictionary<int, IndexEntry> entries = [];
        for (int index = start + 1;
             index < lines.Length && !lines[index].StartsWith("## ", StringComparison.Ordinal);
             index++)
        {
            Match match = IndexRowPattern().Match(lines[index].Trim());
            if (!match.Success)
            {
                continue;
            }

            int number = int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture);

            Assert.False(
                entries.ContainsKey(number),
                $"The roadmap ADR index lists {Format(number)} more than once.");

            entries[number] = new IndexEntry(
                number,
                match.Groups["link"].Value,
                match.Groups["title"].Value.Trim(),
                match.Groups["milestone"].Value.Trim());
        }

        return entries;
    }

    /// <summary>
    /// The documents a contributor reads before touching the tree, which cite the same
    /// decisions as the ADRs themselves.
    /// </summary>
    private static IReadOnlyList<string> GetDocumentationPaths(string root)
    {
        List<string> paths =
        [
            .. Directory.GetFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories),
        ];

        foreach (string name in ScannedDocuments)
        {
            string path = Path.Combine(root, name);
            if (File.Exists(path))
            {
                paths.Add(path);
            }
        }

        paths.Sort(StringComparer.Ordinal);

        return paths;
    }

    private static string Format(int number) => number.ToString("0000", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(?<number>\d{4})-(?<title>[a-z0-9]+(?:-[a-z0-9]+)*)\.md$", RegexOptions.CultureInvariant)]
    private static partial Regex FileNamePattern();

    [GeneratedRegex(@"^# ADR-(?<number>\d{4}): (?<title>\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(
        @"^(?<kind>Proposed|Accepted|Rejected|Deprecated|Superseded by (?<target>\d{4}))"
        + @"(?:\s+(?:\u2014|\u2013|-)\s+(?<date>\d{4}-\d{2}-\d{2}))?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex StatusPattern();

    [GeneratedRegex(@"^## \d+\. ADR index$", RegexOptions.CultureInvariant)]
    private static partial Regex IndexHeadingPattern();

    [GeneratedRegex(
        @"^\| \[(?<number>\d{4})\]\((?<link>[^)]+)\) \| (?<title>.+?) \| (?<milestone>[^|]+) \|$",
        RegexOptions.CultureInvariant)]
    private static partial Regex IndexRowPattern();

    [GeneratedRegex(@"^\| Decisions \| (?<count>\d+) ADRs? in `docs/adr/` \|$", RegexOptions.CultureInvariant)]
    private static partial Regex DecisionsRowPattern();

    [GeneratedRegex(@"^(?:\u2014|-|All|M[1-7](?:, M[1-7])*)$", RegexOptions.CultureInvariant)]
    private static partial Regex MilestonePattern();

    [GeneratedRegex(@"ADR-(?<number>\d{4})", RegexOptions.CultureInvariant)]
    private static partial Regex AdrReferencePattern();

    [GeneratedRegex(@"\[[^\]]*\]\((?<target>[^)\s]+)(?:\s+""[^""]*"")?\)", RegexOptions.CultureInvariant)]
    private static partial Regex RelativeLinkPattern();

    /// <summary>One ADR file, split into the parts ADR-0001 makes mandatory.</summary>
    private sealed record AdrDocument(
        string FileName,
        string Text,
        string Heading,
        int HeadingOffset,
        int Number,
        int HeadingNumber,
        string Title,
        string Status,
        IReadOnlyList<string> Sections,
        IReadOnlyDictionary<string, string> Bodies);

    /// <summary>One row of the roadmap's ADR index.</summary>
    private sealed record IndexEntry(int Number, string Link, string Title, string Milestone);

    /// <summary>
    /// A throwaway <c>docs/</c> tree holding exactly the corpus one case needs, so each
    /// rule can be shown to reject something instead of only shown to pass.
    /// </summary>
    private sealed class CorpusFixture : IDisposable
    {
        public CorpusFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "aether-aprs-adr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(Root, "docs", "adr"));
        }

        public string Root { get; }

        /// <summary>Writes a well-formed ADR, optionally defective in one specific way.</summary>
        public void WriteAdr(
            string fileName,
            string title,
            string status,
            string? date = null,
            string? omitted = null,
            bool reorder = false,
            bool withLicense = true)
        {
            string number = FileNamePattern().Match(fileName) is { Success: true } nameMatch
                ? nameMatch.Groups["number"].Value
                : "0001";

            List<string> lines = [];

            if (withLicense)
            {
                lines.AddRange(
                [
                    "<!--",
                    "This file is part of AetherAprs",
                    "SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>",
                    License,
                    "-->",
                    string.Empty,
                ]);
            }

            lines.Add($"# ADR-{number}: {title}");
            lines.Add(string.Empty);

            string statusLine = date is null ? status : $"{status} \u2014 {date}";
            IEnumerable<string> sections = reorder
                ? [.. RequiredSections.Skip(1), RequiredSections[0]]
                : RequiredSections;

            foreach (string section in sections)
            {
                if (string.Equals(section, omitted, StringComparison.Ordinal))
                {
                    continue;
                }

                lines.Add($"## {section}");
                lines.Add(string.Empty);
                lines.Add(string.Equals(section, "Status", StringComparison.Ordinal) ? statusLine : "Recorded.");
                lines.Add(string.Empty);
            }

            WriteDocument(Path.Combine("docs", "adr", fileName), string.Join('\n', lines));
        }

        public void WriteRoadmap(
            IReadOnlyList<(int Number, string FileName, string Title, string Milestone)> entries,
            int? decisionsCount = null)
        {
            List<string> lines =
            [
                "# Corpus Roadmap",
                string.Empty,
                "| Field | Value |",
                "|---|---|",
                $"| Decisions | {decisionsCount ?? entries.Count} ADRs in `docs/adr/` |",
                string.Empty,
                "## 1. ADR index",
                string.Empty,
                "| ADR | Title | Milestone |",
                "|---|---|---|",
            ];

            foreach ((int number, string fileName, string title, string milestone) in entries)
            {
                lines.Add($"| [{Format(number)}](adr/{fileName}) | {title} | {milestone} |");
            }

            WriteDocument(Path.Combine("docs", "ROADMAP.md"), string.Join('\n', lines));
        }

        public void AppendToAdr(string fileName, string content)
        {
            string path = Path.Combine(Root, "docs", "adr", fileName);
            File.WriteAllText(path, File.ReadAllText(path) + content);
        }

        public void TrimFinalNewline(string fileName)
        {
            string path = Path.Combine(Root, "docs", "adr", fileName);
            File.WriteAllText(path, File.ReadAllText(path).TrimEnd('\n'));
        }

        public void WriteDocument(string relativePath, string content) =>
            File.WriteAllText(Path.Combine(Root, relativePath), content);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp directory is not worth failing a test over.
            }
            catch (UnauthorizedAccessException)
            {
                // The same holds for a directory the file system still holds open.
            }
        }
    }
}
