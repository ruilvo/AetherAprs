// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Guards the end-to-end boot contract: the job must build the Release configuration,
/// boot the package it built, and judge the boot by application state instead of
/// process liveness.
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
        // building Debug, which compiles out the Release-only code paths the package
        // ships.
        Assert.Contains("build-release-apk.sh", build, StringComparison.Ordinal);
        Assert.DoesNotContain("-c Debug", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("Configuration=Debug", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootJobTargetsTheEmulatorArchitectureWithoutChangingTheBuild()
    {
        string workflow = Read(WorkflowRelativePath);

        // An emulator is x86_64; publishing arm64 would fail at install. The RID is the
        // only thing allowed to differ from a release, so the job must not reach for
        // build switches that change what is compiled.
        Assert.Contains("ANDROID_RID: android-x64", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("-p:PublishTrimmed", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("-p:PublishAot", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootJobChecksStateInsteadOfProcessLiveness()
    {
        string script = Read(ScriptRelativePath);

        // pidof proves only that something did not crash, and the application catches
        // every startup failure, so it proves nothing about startup at all.
        Assert.DoesNotContain("pidof", script, StringComparison.Ordinal);

        // The resumed assertion must not be pinned to one Android release's dump format:
        // API 34 reports topResumedActivity= where older releases reported
        // mResumedActivity=, and matching only the latter made a perfectly healthy boot
        // fail as "not resumed".
        Assert.Contains("topResumedActivity|mResumedActivity", script, StringComparison.Ordinal);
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
        string runner = Read(".github/scripts/run-emulator-boot.sh");

        // A signed release package is the only one a device accepts, and the job must
        // boot the same file it located rather than rebuilding it inside the sandbox.
        Assert.Contains("steps.apk.outputs.apk_path", install, StringComparison.Ordinal);
        Assert.Contains("*-Signed.apk", Read(WorkflowRelativePath), StringComparison.Ordinal);
        Assert.Contains("android-boot-check.sh", runner, StringComparison.Ordinal);
        Assert.Contains("adb install -r", runner, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootJobPublishesTheDeviceLogOnFailure()
    {
        string workflow = Read(WorkflowRelativePath);

        // The runner disappears with the job, so a red run without the device log is
        // not diagnosable at all. The collection itself lives in the script, because it
        // has to run inside the emulator session rather than after it.
        Assert.Contains("if: always()", workflow, StringComparison.Ordinal);
        Assert.Contains("collect-device-log.sh", workflow, StringComparison.Ordinal);
        Assert.Contains("upload-artifact", workflow, StringComparison.Ordinal);

        string script = Read(".github/scripts/collect-device-log.sh");
        Assert.Contains("logcat -d", script, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedBootAlwaysLeavesEvidence()
    {
        string workflow = Read(WorkflowRelativePath);
        string boot = GetStepBlock(workflow, "Boot the APK on an emulator");

        // An empty artifact directory is indistinguishable from a collector that ran and
        // found nothing. The check's own output is teed into the artifacts so the reason
        // it gave up survives the emulator being torn down.
        Assert.Contains("run-emulator-boot.sh", boot, StringComparison.Ordinal);

        // The collector must say why it captured nothing rather than writing empty files.
        string collector = Read(".github/scripts/collect-device-log.sh");
        Assert.Contains("collection-summary.txt", collector, StringComparison.Ordinal);
        Assert.Contains("if [ ! -s \"$path\" ]", collector, StringComparison.Ordinal);

        // The emulator action runs every line of its `script` input as a separate
        // `sh -c`, so variables, `set` options and EXIT traps do not survive between
        // lines. Anything multi-line must live in a script file instead: inline, the
        // trap was lost and the artifact path expanded to nothing.
        Assert.Contains("run-emulator-boot.sh", boot, StringComparison.Ordinal);

        int scriptLines = boot.Split('\n')
            .Count(line => line.TrimStart().StartsWith("set ", StringComparison.Ordinal));
        Assert.True(
            scriptLines == 0,
            "The emulator script must not set shell options inline; the action runs each line separately.");

        string runner = Read(".github/scripts/run-emulator-boot.sh");
        Assert.Contains("trap collect EXIT", runner, StringComparison.Ordinal);
        Assert.Contains("BASH_SOURCE", runner, StringComparison.Ordinal);
        Assert.Contains("tee \"$ARTIFACTS/boot-check.log\"", runner, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCollectorSummaryIsAppendedAcrossRuns()
    {
        string collector = Read(".github/scripts/collect-device-log.sh");

        // The collector runs twice: from the trap while the emulator is alive, and from
        // the post-session safety net after it is killed. Truncating the summary made the
        // second run erase the first run's successes, so a green build's artifact read as
        // though nothing had been captured.
        // A single '>' truncates; '>>' appends. Matching on the redirect that ends the
        // line keeps ">>" from satisfying a check for ">".
        string[] truncating = [.. collector.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Contains("$SUMMARY", StringComparison.Ordinal)
                && !line.Contains(">>", StringComparison.Ordinal))];
        Assert.Empty(truncating);
        Assert.Contains(">> \"$SUMMARY\"", collector, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBlankShellCheckPollsInsteadOfSamplingOnce()
    {
        string script = Read(".github/scripts/android-boot-check.sh");

        // A resumed activity has not necessarily drawn yet; on a software-rendered
        // emulator the first frame can arrive seconds later. Sampling gfxinfo once, right
        // after the resume check, reported a healthy app as a blank shell - and the
        // diagnostic dump one second later showed the frame.
        int loopStart = script.IndexOf("while [ $SECONDS -lt $deadline ]", StringComparison.Ordinal);
        int loopEnd = script.IndexOf("done", loopStart, StringComparison.Ordinal);
        Assert.True(loopStart >= 0 && loopEnd > loopStart, "the boot check no longer polls.");

        string loop = script[loopStart..loopEnd];
        Assert.Contains("Total frames rendered: [1-9]", loop, StringComparison.Ordinal);
        Assert.Contains("rendered=true", loop, StringComparison.Ordinal);
    }

    [Fact]
    public void EmulatorConfigurationIsASeparateReusableJob()
    {
        string workflow = Read(WorkflowRelativePath);

        // Configuring the device and booting the app change at different rates: the
        // image depends only on the API level and profile, while the APK changes on
        // every commit. Splitting them lets the image be cached instead of rebuilt
        // for every pull request.
        Assert.Contains("prepare-emulator:", workflow, StringComparison.Ordinal);
        Assert.Contains("needs: prepare-emulator", workflow, StringComparison.Ordinal);
        Assert.Contains("actions/cache@", workflow, StringComparison.Ordinal);
        Assert.Contains("cache-hit != 'true'", workflow, StringComparison.Ordinal);

        // One definition of the device, so the cached image and the booted image cannot
        // disagree about the API level or the profile.
        Assert.Contains("EMULATOR_API_LEVEL", workflow, StringComparison.Ordinal);
        Assert.Contains("EMULATOR_PROFILE", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("api-level: 34", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("profile: pixel", workflow, StringComparison.Ordinal);

        // The jobs run on different machines, so preparing the image in one job only
        // helps the other if it restores the same cache entry. A miss must fail rather
        // than quietly create a second AVD, which would make the split pointless.
        Assert.Contains("fail-on-cache-miss: true", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDeviceLogIsCollectedInsideTheEmulatorSession()
    {
        string workflow = Read(WorkflowRelativePath);
        string boot = GetStepBlock(workflow, "Boot the APK on an emulator");
        string runner = Read(".github/scripts/run-emulator-boot.sh");

        // The emulator is torn down with the step that started it, so a later step that
        // calls adb blocks on a device that no longer exists and hangs the job. The
        // collection therefore runs from a trap inside the session.
        Assert.Contains("collect-device-log.sh", runner, StringComparison.Ordinal);
        Assert.Contains("trap", runner, StringComparison.Ordinal);
        Assert.Contains("run-emulator-boot.sh", boot, StringComparison.Ordinal);

        string[] laterSteps = [.. new[] { "Upload the device log" }
            .Select(name => GetStepBlock(workflow, name))];
        foreach (string step in laterSteps)
        {
            Assert.DoesNotContain("adb ", step, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EveryDeviceQueryIsBounded()
    {
        string script = Read(".github/scripts/collect-device-log.sh");

        // This script runs while the emulator is going away. An unbounded adb would wait
        // for a device that is already gone and hang the job instead of explaining it.
        //
        // The capture helper is the one place allowed to name adb: it applies the
        // timeout itself, so callers cannot forget it. Everything else must go through
        // that helper.
        string[] adbLines = [.. script.Split('\n')
            .Select(line => line.Trim())
            .Where(line => !line.StartsWith('#') && line.Contains("adb ", StringComparison.Ordinal))];

        string[] unbounded = [.. adbLines
            .Where(line => !line.Contains("timeout ", StringComparison.Ordinal)
                && !line.StartsWith("capture ", StringComparison.Ordinal))];

        Assert.Empty(unbounded);

        // Every device query outside the helper goes through it.
        Assert.Contains("\"timeout\" 30", script, StringComparison.Ordinal);
        Assert.Contains("capture logcat.txt adb logcat -d", script, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryJobThatRunsTheEmulatorEnablesKvm()
    {
        string workflow = Read(WorkflowRelativePath);

        // Each job starts on a fresh virtual machine, so a KVM rule installed by one job
        // does not exist in the next. Without it the action falls back to "-accel off",
        // which cannot boot inside the timeout - the failure the split first introduced.
        int jobsWithEmulator = 0;
        foreach (string jobName in new[] { "prepare-emulator", "boot-release-apk" })
        {
            int start = workflow.IndexOf($"\n  {jobName}:", StringComparison.Ordinal);
            Assert.True(start >= 0, $"The workflow no longer has a '{jobName}' job.");

            int next = workflow.IndexOf("\n  prepare-emulator:", start + 1, StringComparison.Ordinal);
            if (next < 0)
            {
                next = workflow.IndexOf("\n  boot-release-apk:", start + 1, StringComparison.Ordinal);
            }

            string job = next < 0 ? workflow[start..] : workflow[start..next];
            Assert.Contains("99-kvm4all.rules", job, StringComparison.Ordinal);
            jobsWithEmulator++;
        }

        Assert.Equal(2, jobsWithEmulator);

        // The action's default probe disables acceleration when KVM is not yet visible;
        // the decision is pinned so a green run cannot come from a silent fallback.
        Assert.Contains("disable-linux-hw-accel: false", workflow, StringComparison.Ordinal);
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
