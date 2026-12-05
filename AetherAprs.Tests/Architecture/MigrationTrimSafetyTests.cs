// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Guards the one thing a trimmed release cannot discover for itself: EF finds
/// migrations by scanning the assembly for <c>Migration</c>-derived types, so the
/// trimmer deletes them unless something names each one.
/// </summary>
/// <remarks>
/// A missing entry is not a compile error and not a test failure anywhere else: the
/// untrimmed build still migrates correctly, and only the release APK fails, with
/// "no such table" on the first query during startup. The comparison is against the
/// source tree rather than the built assembly so it works before publish.
/// </remarks>
public sealed partial class MigrationTrimSafetyTests
{
    private const string MigrationsDirectory = "AetherAprs/Data/Migrations";
    private const string DescriptorPath = "AetherAprs.Android/LinkDescription.Migrations.xml";

    [Fact]
    public void EveryMigration_IsNamedByTheCatalog()
    {
        IReadOnlyList<string> migrations = ReadMigrationTypes();
        IReadOnlyList<string> named = ReadDescriptorTypes();

        string[] missing = [.. migrations
            .Where(name => !named.Contains(name, StringComparer.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)];

        Assert.True(
            missing.Length == 0,
            "These migrations are not in " + DescriptorPath + ", so a trimmed release would delete them and "
            + "boot without their tables: " + string.Join(", ", missing));
    }

    [Fact]
    public void TheCatalog_DoesNotNameAMigrationThatNoLongerExists()
    {
        IReadOnlyList<string> migrations = ReadMigrationTypes();
        IReadOnlyList<string> named = ReadDescriptorTypes();

        string[] stale = [.. named
            .Where(name => !migrations.Contains(name, StringComparer.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)];

        // A stale name keeps a deleted type alive in the trimmer's view, so the catalog
        // stops describing the migrations that actually ship.
        Assert.True(
            stale.Length == 0,
            $"These types are rooted in {DescriptorPath} but no longer exist as migrations: "
            + string.Join(", ", stale));
    }

    [Fact]
    public void TheDescriptor_IsRegisteredByTheProjectThatRunsTheLinker()
    {
        // The linker only reads the LinkDescription items of the project that runs it.
        // A descriptor in the class library is silently ignored, which is exactly how
        // the first attempt at this fix passed its own test and still shipped a crash.
        string project = File.ReadAllText(Path.Combine(
            SourceScanner.FindRepositoryRoot(),
            "AetherAprs.Android",
            "AetherAprs.Android.csproj"));

        Assert.Contains("<LinkDescription Include=\"LinkDescription.Migrations.xml\" />", project, StringComparison.Ordinal);

        // Rooting the assembly would keep far more than the migrations and would hide
        // the next trimmer hazard instead of naming it.
        Assert.DoesNotContain("TrimmerRootAssembly", project, StringComparison.Ordinal);
    }

    /// <summary>
    /// Reads the migration classes from the source, which is the set EF would find in
    /// an untrimmed build.
    /// </summary>
    private static IReadOnlyList<string> ReadMigrationTypes()
    {
        string directory = Path.Combine(
            SourceScanner.FindRepositoryRoot(),
            MigrationsDirectory.Replace('/', Path.DirectorySeparatorChar));

        Assert.True(Directory.Exists(directory), $"The migrations directory is missing at {directory}.");

        List<string> names = [];
        foreach (string path in Directory.GetFiles(directory, "*.cs"))
        {
            string text = File.ReadAllText(path);
            Match match = MigrationClassPattern().Match(text);
            if (match.Success)
            {
                names.Add(match.Groups["name"].Value);
            }
        }

        Assert.NotEmpty(names);
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    /// <summary>Reads the type names the descriptor preserves.</summary>
    private static IReadOnlyList<string> ReadDescriptorTypes()
    {
        string path = Path.Combine(
            SourceScanner.FindRepositoryRoot(),
            DescriptorPath.Replace('/', Path.DirectorySeparatorChar));

        Assert.True(File.Exists(path), $"The trimmer descriptor is missing at {path}.");

        return [.. DescriptorTypePattern()
            .Matches(File.ReadAllText(path))
            .Select(match => match.Groups["type"].Value.Split('.').Last())
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Matches a generated migration's class declaration.</summary>
    [GeneratedRegex(@"public\s+partial\s+class\s+(?<name>\w+)\s*:\s*Migration\b", RegexOptions.CultureInvariant)]
    private static partial Regex MigrationClassPattern();

    /// <summary>Matches one preserved type entry in the descriptor.</summary>
    [GeneratedRegex(@"<type\s+fullname=""(?<type>[^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex DescriptorTypePattern();
}
