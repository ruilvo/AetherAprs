// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Text.RegularExpressions;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Guards the end-to-end boot contract: the job must exercise the release configuration
/// (trimming and ReadyToRun included), boot the package it built, and judge the boot by
/// application state instead of process liveness.
/// </summary>
/// <remarks>
/// The workflow this replaces asserted only that the process id still existed, which a
/// blank screen and a failed startup sequence both satisfy. These rules fail if the job
/// drifts back to that shape.
/// </remarks>
public sealed class BootWorkflowTests
{
    private const string WorkflowRelativePath = ".github/workflows/e2e-boot.yml";
    private const string ScriptRelativePath = ".github/scripts/android-boot-check.sh";

    [Fact]
    public void TheBootJobPublishesTheReleaseConfiguration()
    {
        string workflow = Read(WorkflowRelativePath);
        string build = GetStepBlock(workflow, "Build the release APK");

        // The release script hardcodes -c Release; what must not happen is the job
        // building Debug, which compiles out the ReadyToRun and trimming paths the
        // release ships.
        Assert.Contains("build-release-apk.sh", build, StringComparison.Ordinal);
        Assert.DoesNotContain("-c Debug", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("Configuration=Debug", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootJobTargetsTheEmulatorArchitectureWithoutChangingReleaseProperties()
    {
        string workflow = Read(WorkflowRelativePath);

        // An emulator is x86_64; publishing arm64 would fail at install. Only the RID
        // may differ from a release, so trimming and ReadyToRun must not be disabled.
        Assert.Contains("ANDROID_RID: android-x64", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("PublishTrimmed=false", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("PublishReadyToRun=false", workflow, StringComparison.Ordinal);
        Assert.Contains("Verify the package is trimmed and precompiled", workflow, StringComparison.Ordinal);
        Assert.Contains(".r2r.dll", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootJobChecksStateInsteadOfProcessLiveness()
    {
        string script = Read(ScriptRelativePath);

        // pidof proves only that something did not crash, and the application catches
        // every startup failure, so it proves nothing about startup at all.
        Assert.DoesNotContain("pidof", script, StringComparison.Ordinal);

        Assert.Contains("mResumedActivity", script, StringComparison.Ordinal);
        Assert.Contains("dumpsys gfxinfo", script, StringComparison.Ordinal);
        Assert.Contains("SchemaVersion", script, StringComparison.Ordinal);
        Assert.Contains("FATAL EXCEPTION", script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootCheckPollsInsteadOfSleepingAFixedBudget()
    {
        string script = Read(ScriptRelativePath);

        // A fixed sleep either wastes minutes or races a slow emulator; the check
        // polls the state it needs until its own deadline.
        Assert.Contains("while [ $SECONDS -lt $deadline ]", script, StringComparison.Ordinal);
        Assert.Contains("BOOT_TIMEOUT_SECONDS", script, StringComparison.Ordinal);
        Assert.Contains("POLL_INTERVAL_SECONDS", script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootJobInstallsTheSignedPackageItBuilt()
    {
        string workflow = Read(WorkflowRelativePath);
        string install = GetStepBlock(workflow, "Boot the APK on an emulator");

        // A signed release package is the only one a device accepts, and the job must
        // boot the same file it located rather than rebuilding it inside the sandbox.
        Assert.Contains("steps.apk.outputs.apk_path", install, StringComparison.Ordinal);
        Assert.Contains("*-Signed.apk", Read(WorkflowRelativePath), StringComparison.Ordinal);
        Assert.Contains("android-boot-check.sh", install, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootJobPublishesTheDeviceLogOnFailure()
    {
        string workflow = Read(WorkflowRelativePath);

        // The runner disappears with the job, so a red run without the device log is
        // not diagnosable at all.
        Assert.Contains("if: always()", workflow, StringComparison.Ordinal);
        Assert.Contains("logcat -d", workflow, StringComparison.Ordinal);
        Assert.Contains("upload-artifact", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootJobRunsForReleaseTagsAndReviewableChanges()
    {
        string workflow = Read(WorkflowRelativePath);

        Assert.Contains("tags:", workflow, StringComparison.Ordinal);
        Assert.Contains("'v*'", workflow, StringComparison.Ordinal);
        Assert.Contains("pull_request:", workflow, StringComparison.Ordinal);
        Assert.Contains("AetherAprs.Android/**", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootCheckFailsWhenTheSettingsStepDidNotPersist()
    {
        string script = Read(ScriptRelativePath);

        // The settings document is written only after the container resolved the
        // database factory, the settings adapter loaded and migration succeeded, so it
        // is the one black-box proof that startup actually reached the end.
        Assert.Contains("Android/media", script, StringComparison.Ordinal);
        Assert.Contains("persisted", script, StringComparison.Ordinal);
        Assert.Contains("never persisted", script, StringComparison.Ordinal);
    }

    private static string Read(string relativePath)
    {
        string path = Path.Combine(
            SourceScanner.FindRepositoryRoot(),
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"The file is missing at {path}.");
        return File.ReadAllText(path);
    }

    /// <summary>Extracts one step of the workflow, from its name up to the next step.</summary>
    private static string GetStepBlock(string workflow, string stepName)
    {
        const string stepIndent = "\n      - name: ";
        int start = workflow.IndexOf(stepIndent + stepName, StringComparison.Ordinal);
        Assert.True(start >= 0, $"The boot workflow no longer has a step named '{stepName}'.");

        int nextStep = workflow.IndexOf(
            stepIndent,
            start + stepIndent.Length + stepName.Length,
            StringComparison.Ordinal);
        return nextStep < 0 ? workflow[start..] : workflow[start..nextStep];
    }
}
