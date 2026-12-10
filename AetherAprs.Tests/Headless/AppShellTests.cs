// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Views.Pages;

using Avalonia.Controls;
using Avalonia.VisualTree;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Drives the running shell the way an operator does: it starts, it shows a page with
/// real controls, and the tabs switch the page that is on screen.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class AppShellTests
{
    [Fact]
    public async Task TheApp_StartsAndShowsTheHomePage()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(ShippedSettings());

            Assert.True(app.Report.Succeeded, "startup must complete for the shell to be usable");

            // The page is rendered through the ViewLocator, so finding the type proves
            // the data template routed the view model to its view rather than to the
            // "missing view" fallback.
            HomePage home = app.FindPage<HomePage>();
            Assert.True(home.IsVisible);
            Assert.True(home.Bounds.Width > 0 && home.Bounds.Height > 0, "the page must be laid out");

            // Real content, not an empty shell.
            Assert.Contains(home.GetVisualDescendants().OfType<Button>(), button => button.IsVisible);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheTabStrip_ShowsEveryRootPage()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(ShippedSettings());

            foreach (string header in new[] { "Home", "Messages", "Packets", "Ports", "Settings" })
            {
                Assert.True(
                    app.FindVisibleTextBlock(header) is not null,
                    $"{app.DescribeTree()}The '{header}' tab is not on screen.");
            }
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TappingTheSettingsTab_ShowsTheSettingsPage()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(ShippedSettings());

            // The assertion before the tap makes the failure honest: the page must be
            // absent now, or "it appeared" would prove nothing.
            Assert.Empty(app.Window.GetVisualDescendants().OfType<SettingsPage>());

            app.TapTab("Settings");

            SettingsPage settings = app.FindPage<SettingsPage>();
            Assert.True(settings.IsVisible);
            Assert.Equal(4, app.Shell.SelectedTabIndex);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TappingBackToHome_ShowsTheHomePageAgain()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(ShippedSettings());

            app.TapTab("Settings");
            app.FindPage<SettingsPage>();

            app.TapTab("Home");

            app.FindPage<HomePage>();
            Assert.Equal(0, app.Shell.SelectedTabIndex);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task EveryRootPage_RendersThroughItsViewLocatorEntry()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(ShippedSettings());

            app.TapTab("Messages");
            app.FindPage<MessagesPage>();

            app.TapTab("Packets");
            app.FindPage<PacketsPage>();

            app.TapTab("Ports");
            app.FindPage<PortsPage>();

            app.TapTab("Settings");
            app.FindPage<SettingsPage>();

            // A view model with no locator entry renders a placeholder naming the type,
            // so searching for that text proves no tab silently fell back.
            TextBlock? placeholder = app.Window.GetVisualDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(block => block.Text?.Contains("ViewLocator", System.StringComparison.Ordinal) == true);
            Assert.Null(placeholder);
        }, TestContext.Current.CancellationToken);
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
