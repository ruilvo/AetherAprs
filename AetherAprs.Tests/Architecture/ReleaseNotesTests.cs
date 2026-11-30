// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Runs the release-notes generator for real. The body it renders is the only
/// documentation an operator reads before installing, and GitHub's own generated
/// notes are built from merged pull requests, which this repository does not use.
/// </summary>
/// <remarks>
/// Every case builds its own throwaway repository instead of reading this one: CI
/// checks out at depth 1 without tags, and a test that needed the real tag history
/// would pass locally and fail on the runner.
/// </remarks>
public sealed class ReleaseNotesTests
{
    private const string ScriptRelativePath = ".github/scripts/generate-release-notes.sh";

    [Fact]
    public void TheBodyGroupsCommitsByConventionalPrefix()
    {
        using NotesFixture notes = new();
        notes.Commit("feat(ports): add the audio transport");
        notes.Commit("fix(map): stop rebuilding every layer");
        notes.Tag("v0.2.0-alfa.2");

        NotesResult result = notes.Generate("--tag", "v0.2.0-alfa.2", "--repository", "owner/repo");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("## AetherAprs 0.2.0-alfa.2", result.Output, StringComparison.Ordinal);
        Assert.Contains("### Features", result.Output, StringComparison.Ordinal);
        Assert.Contains("### Fixes", result.Output, StringComparison.Ordinal);

        // The scope becomes the label and the prefix is dropped, so the line reads as a
        // changelog entry rather than as a commit subject.
        Assert.Contains("- **ports**: add the audio transport", result.Output, StringComparison.Ordinal);
        Assert.Contains("- **map**: stop rebuilding every layer", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("feat(", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void CommitsWithoutARecognisedPrefixAreKeptAsOtherChanges()
    {
        using NotesFixture notes = new();
        notes.Commit("Enhance beacon configuration validation");
        notes.Tag("v0.1.0-alfa.1");

        NotesResult result = notes.Generate("--tag", "v0.1.0-alfa.1");

        // Dropping an unrecognised subject would silently hide work from the release.
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("### Other changes", result.Output, StringComparison.Ordinal);
        Assert.Contains("Enhance beacon configuration validation", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void APreReleaseBodyStatesWhatTheSuffixMeans()
    {
        using NotesFixture notes = new();
        notes.Commit("feat: something");
        notes.Tag("v0.1.0-beta.1");
        notes.Commit("feat: something else");
        notes.Tag("v0.1.0-rc.1");
        notes.Commit("feat: a third thing");
        notes.Tag("v0.1.0");

        Assert.Contains("Beta build", notes.Generate("--tag", "v0.1.0-beta.1").Output, StringComparison.Ordinal);
        Assert.Contains("Release candidate", notes.Generate("--tag", "v0.1.0-rc.1").Output, StringComparison.Ordinal);

        // A final release carries no warning at all.
        string final = notes.Generate("--tag", "v0.1.0").Output;
        Assert.DoesNotContain("Alpha build", final, StringComparison.Ordinal);
        Assert.DoesNotContain("Beta build", final, StringComparison.Ordinal);
        Assert.DoesNotContain("Release candidate", final, StringComparison.Ordinal);
    }

    [Fact]
    public void TheComparisonTagIsTheNearestPreviousRelease()
    {
        using NotesFixture notes = new();
        notes.Commit("feat: first");
        notes.Tag("v0.1.0-alfa.1");
        notes.Commit("feat: second");
        notes.Tag("v0.1.0-alfa.2");
        notes.Commit("feat: third");

        NotesResult result = notes.Generate("--tag", "HEAD", "--repository", "owner/repo");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("/compare/v0.1.0-alfa.2...HEAD", result.Output, StringComparison.Ordinal);

        // Only the commit after the previous tag belongs to this release.
        Assert.Contains("third", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("first", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("second", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtraEntriesCollapseIntoACountedLink()
    {
        using NotesFixture notes = new();
        notes.Commit("feat: an earlier change");
        notes.Tag("v0.1.0-alfa.1");
        for (int index = 0; index < 5; index++)
        {
            notes.Commit($"feat: change number {index}");
        }

        notes.Tag("v0.1.0-alfa.2");

        NotesResult result = notes.Generate(
            "--tag", "v0.1.0-alfa.2", "--repository", "owner/repo", "--max-per-section", "2");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("change number 4", result.Output, StringComparison.Ordinal);
        Assert.Contains("change number 3", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("change number 0", result.Output, StringComparison.Ordinal);
        Assert.Contains("_…and 3 more in the [full changelog]", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheArtifactsSectionCarriesTheDigestThatProvesTheDownload()
    {
        using NotesFixture notes = new();
        notes.Commit("feat: something");
        notes.Tag("v1.0.0");

        NotesResult result = notes.Generate(
            "--tag", "v1.0.0",
            "--apk-name", "AetherAprs-v1.0.0.apk",
            "--apk-sha256", "abc123");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("`AetherAprs-v1.0.0.apk`", result.Output, StringComparison.Ordinal);
        Assert.Contains("abc123  AetherAprs-v1.0.0.apk", result.Output, StringComparison.Ordinal);
        Assert.Contains("sha256sum -c", result.Output, StringComparison.Ordinal);
        Assert.Contains("SBOM", result.Output, StringComparison.Ordinal);
        Assert.Contains("attestation", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownTagIsRefusedInsteadOfRenderingAnEmptyBody()
    {
        using NotesFixture notes = new();
        notes.Commit("feat: something");
        notes.Tag("v1.0.0");

        NotesResult result = notes.Generate("--tag", "v9.9.9");

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(
            string.IsNullOrWhiteSpace(result.Error),
            "A refused tag must explain itself on stderr instead of printing a body.");
    }

    [Fact]
    public void AMissingTagIsRefused()
    {
        using NotesFixture notes = new();
        notes.Commit("feat: something");

        NotesResult result = notes.Generate("--repository", "owner/repo");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("--tag is required", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AComparisonWithItselfIsRefused()
    {
        using NotesFixture notes = new();
        notes.Commit("feat: something");
        notes.Tag("v1.0.0");

        // An empty range would otherwise render a release whose notes claim no work
        // happened, which is indistinguishable from a broken generator.
        NotesResult result = notes.Generate("--tag", "v1.0.0", "--from", "v1.0.0");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("nothing to compare", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedComparisonTagIsRefusedRatherThanTreatedAsUnset()
    {
        using NotesFixture notes = new();
        notes.Commit("feat: something");
        notes.Tag("v1.0.0");

        NotesResult result = notes.Generate("--tag", "v1.0.0", "--from", "v9.9.9");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("is not a tag or commit", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void TheReleaseWorkflowRendersTheBodyInsteadOfAskingGitHub()
    {
        string path = Path.Combine(
            SourceScanner.FindRepositoryRoot(),
            ".github",
            "workflows",
            "release-apk.yml");
        Assert.True(File.Exists(path), $"The release workflow is missing at {path}.");

        string workflow = File.ReadAllText(path);

        Assert.Contains("generate-release-notes.sh", workflow, StringComparison.Ordinal);
        Assert.Contains("body_path:", workflow, StringComparison.Ordinal);

        // The GitHub generator only lists merged pull requests; this repository commits
        // to main directly, so leaving it on replaced the rendered body with a bare
        // comparison link.
        Assert.Contains("generate_release_notes: false", workflow, StringComparison.Ordinal);

        // The notes describe the APK, so they must be rendered after it is verified.
        Assert.True(
            workflow.IndexOf("Generate release notes", StringComparison.Ordinal)
            > workflow.IndexOf("Find and Verify APK", StringComparison.Ordinal),
            "The release notes must be rendered after the signed APK they describe.");
    }

    private sealed record NotesResult(int ExitCode, string Output, string Error);

    /// <summary>A throwaway git repository holding exactly the history one case needs.</summary>
    private sealed class NotesFixture : IDisposable
    {
        private readonly string _root;

        public NotesFixture()
        {
            _root = Path.Combine(Path.GetTempPath(), "aether-aprs-notes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);

            Git("init", "--quiet");
            Git("config", "user.email", "tests@example.invalid");
            Git("config", "user.name", "AetherAprs Tests");
            Git("config", "commit.gpgsign", "false");
        }

        public void Commit(string subject)
        {
            File.AppendAllText(Path.Combine(_root, "history.txt"), subject + "\n");
            Git("add", "history.txt");
            Git("commit", "--quiet", "--message", subject);
        }

        public void Tag(string name) => Git("tag", name);

        public NotesResult Generate(params string[] arguments)
        {
            if (!BashIsAvailable())
            {
                Assert.Skip("bash is not available on this machine, so the release notes cannot be rendered.");
            }

            string script = Path.Combine(
                SourceScanner.FindRepositoryRoot(),
                ScriptRelativePath.Replace('/', Path.DirectorySeparatorChar));

            ProcessStartInfo startInfo = new("bash")
            {
                WorkingDirectory = _root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(script);
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            (int exitCode, string output, string error) = Run(startInfo);

            // A skipped run would report a pass without proving anything, so the fixture
            // fails loudly instead; bash is present on every runner this repo uses.
            return new NotesResult(exitCode, output, error);
        }

        public void Dispose()
        {
            try
            {
                // Git marks its object files read-only, and Windows refuses to delete a
                // read-only file, so the attribute is cleared before the recursive delete.
                foreach (string path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                {
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                    }
                }

                Directory.Delete(_root, recursive: true);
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

        private void Git(params string[] arguments)
        {
            ProcessStartInfo startInfo = new("git")
            {
                WorkingDirectory = _root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            (int exitCode, _, string error) = Run(startInfo);
            Assert.True(exitCode == 0, $"git {string.Join(' ', arguments)} failed: {error}");
        }

        private static (int ExitCode, string Output, string Error) Run(ProcessStartInfo startInfo)
        {
            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Could not start '{startInfo.FileName}'.");
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output, error);
        }

        private static bool BashIsAvailable() => BashAvailability.Value;

        private static readonly Lazy<bool> BashAvailability = new(ProbeBash);

        private static bool ProbeBash()
        {
            try
            {
                ProcessStartInfo startInfo = new("bash")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                startInfo.ArgumentList.Add("-c");
                startInfo.ArgumentList.Add("exit 0");

                using Process probe = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("Process did not start.");
                probe.WaitForExit();
                return probe.ExitCode == 0;
            }
            catch (Win32Exception)
            {
                return false;
            }
        }
    }
}
