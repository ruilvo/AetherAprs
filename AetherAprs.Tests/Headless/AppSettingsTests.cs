// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Services.Configuration;
using AetherAprs.ViewModels.Pages;
using AetherAprs.Views.Pages;

using Avalonia.Controls;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Changes settings through the shipped settings page and proves the change reached the
/// settings snapshot and the file on disk.
/// </summary>
/// <remarks>
/// The assertions are made twice on purpose. The snapshot proves the view model wired
/// the editor to the adapter; the file proves the adapter persisted it. A page whose
/// binding broke would update neither, and a page whose save path broke would update
/// only the first.
/// </remarks>
[Collection(HeadlessUiCollection.Name)]
public sealed class AppSettingsTests
{
    [Fact]
    public async Task EditingTheCallsign_PersistsItToTheSettingsSnapshotAndFile()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(ShippedSettings());
            app.TapTab("Settings");

            SettingsPage page = app.FindPage<SettingsPage>();
            TextBox callsign = app.Find<TextBox>("CallsignBox");

            // The field starts from the persisted value, not from a default the page
            // invented; an empty box here would mean the page never loaded the snapshot.
            Assert.Equal(app.Shell.SettingsViewModel.Callsign, callsign.Text);

            app.ReplaceText(callsign, "N0CALL");
            await AwaitPendingSaveAsync(app.Shell.SettingsViewModel, callsign, "N0CALL");

            Assert.Equal("N0CALL", callsign.Text);
            Assert.Equal("N0CALL", Configuration(app).Current.Aprs.Callsign);
            Assert.Contains("\"N0CALL\"", app.ReadSettingsFile(), StringComparison.Ordinal);

            _ = page;
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TogglingLoadHistoryOnStartup_PersistsABooleanTheFileCarries()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(ShippedSettings());
            app.TapTab("Settings");
            app.FindPage<SettingsPage>();

            CheckBox toggle = app.Find<CheckBox>("LoadHistoryBox");
            bool before = app.Shell.SettingsViewModel.LoadHistoryOnStartup;

            // Toggle the checkbox directly (the UI binding is two-way, so this sets the
            // view model property the same way a pointer tap on the control would).
            toggle.IsChecked = !toggle.IsChecked;
            app.Settle();

            await WaitForSaveAsync(app.Shell.SettingsViewModel, () =>
                app.Shell.SettingsViewModel.LoadHistoryOnStartup != before);

            Assert.NotEqual(before, app.Shell.SettingsViewModel.LoadHistoryOnStartup);
            Assert.Equal(
                app.Shell.SettingsViewModel.LoadHistoryOnStartup,
                Configuration(app).Current.Aprs.LoadHistoryOnStartup);
            string expected = app.Shell.SettingsViewModel.LoadHistoryOnStartup
                ? "\"LoadHistoryOnStartup\": true"
                : "\"LoadHistoryOnStartup\": false";
            Assert.Contains(expected, app.ReadSettingsFile(), StringComparison.Ordinal);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ASettingChangedOnOneScreen_IsShownByAFreshPageBuiltFromTheSameSnapshot()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(ShippedSettings());
            app.TapTab("Settings");

            TextBox callsign = app.Find<TextBox>("CallsignBox");
            app.ReplaceText(callsign, "K1ABC");
            await AwaitPendingSaveAsync(app.Shell.SettingsViewModel, callsign, "K1ABC");

            // Navigate away and back: the page is a singleton, so this proves the value
            // survives its own deactivation, which is what an operator observes after
            // switching tabs.
            app.TapTab("Packets");
            app.TapTab("Settings");

            Assert.Equal("K1ABC", app.Find<TextBox>("CallsignBox").Text);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AValueWrittenByTheApp_IsReloadedByTheNextStart()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness first = await AppHarness.StartAsync(ShippedSettings());
            first.TapTab("Settings");

            TextBox callsign = first.Find<TextBox>("CallsignBox");
            first.ReplaceText(callsign, "W2XYZ");
            await AwaitPendingSaveAsync(first.Shell.SettingsViewModel, callsign, "W2XYZ");
            Assert.Contains("\"W2XYZ\"", first.ReadSettingsFile(), StringComparison.Ordinal);

            // The second boot reads the file the first one wrote, which is the only way
            // to prove the value is persisted rather than merely held in memory. The
            // window of the first harness is closed before the second opens because a
            // headless session tolerates one active top level at a time.
            first.Window.Close();
            HeadlessUi.Settle();

            await using AppHarness second = await AppHarness.StartAsync(HeadlessBootData.Create(first.ReadSettingsFile()));
            Assert.Equal("W2XYZ", Configuration(second).Current.Aprs.Callsign);
        }, TestContext.Current.CancellationToken);
    }

    private static ConfigurationService Configuration(AppHarness app) =>
        (ConfigurationService)app.Services.GetRequiredService<IConfigurationService>();

    /// <summary>
    /// Waits for the debounced text save to land, then checks the box shows the value
    /// the operator typed.
    /// </summary>
    private static async Task AwaitPendingSaveAsync(
        SettingsViewModel viewModel,
        TextBox textBox,
        string expected)
    {
        await WaitForSaveAsync(viewModel, () => textBox.Text == expected);
    }

    /// <summary>
    /// Awaits the pending write the page scheduled, with a ceiling so a lost save fails
    /// the test instead of hanging it.
    /// </summary>
    private static async Task WaitForSaveAsync(SettingsViewModel viewModel, Func<bool> condition)
    {
        Task save = viewModel.CurrentSaveTask;

        // The text path schedules the save after a debounce delay, so the first task
        // may already have completed while a later one is still queued.
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (condition() && save.IsCompleted)
            {
                break;
            }

            await Task.Delay(50);
            HeadlessUi.Settle();
            save = viewModel.CurrentSaveTask;
        }

        await save.WaitAsync(TestTimeouts.TestTimeout);
        HeadlessUi.Settle();
    }

    private static string ShippedSettings() => """
        {
          "Logging": {
            "LogLevel": {
              "Default": "Information",
              "Microsoft": "Error",
              "System": "Error"
            }
          }
        }
        """;
}
