// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using System.Threading.Tasks;

using AetherAprs.ViewModels.Pages;
using AetherAprs.Views.Pages;

using Avalonia.Controls;
using Avalonia.VisualTree;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Journeys that cross more than one owner: a tab tap reaches the shell, the shell asks
/// the navigation service, the service resolves a page, and the view locator renders it.
/// </summary>
/// <remarks>
/// These assert on the rendered page type rather than on a view model property, because
/// the failure worth catching is the wiring between those owners, not the value a page
/// holds.
/// </remarks>
[Collection(HeadlessUiCollection.Name)]
public sealed class AppNavigationIntegrationTests
{
    [Fact]
    public async Task OpeningAnOverlay_FromAPage_HidesTheTabStripAndShowsTheOverlay()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Packets");
            app.FindPage<PacketsPage>();

            Assert.False(app.Shell.IsOverlayVisible);

            // The button lives in the page and the command lives on its view model; the
            // navigation service is what turns that into a new page.
            app.TapText("Objects");

            Assert.True(app.Shell.IsOverlayVisible);
            app.FindPage<ObjectsPage>();

            // The shell hides the tab strip while an overlay is up, so the root pages
            // must not be reachable behind it.
            TabbedPage tabs = app.Find<TabbedPage>("MainTabbedPage");
            Assert.False(tabs.IsVisible);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ClosingAnOverlay_RestoresTheTabStrip()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Packets");
            app.TapText("Objects");
            Assert.True(app.Shell.IsOverlayVisible);

            // The page's own back affordance is the operator's way out.
            app.TapBack();

            Assert.False(app.Shell.IsOverlayVisible);
            Assert.True(app.Find<TabbedPage>("MainTabbedPage").IsVisible);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheShellKeepsOneViewModelPerTab_AcrossRepeatedVisits()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);

            // Root pages are singletons, so revisiting a tab must not build a second
            // page that would subscribe to the same services and leak.
            app.TapTab("Settings");
            SettingsPage first = app.FindPage<SettingsPage>();

            app.TapTab("Home");
            app.TapTab("Settings");
            SettingsPage second = app.FindPage<SettingsPage>();

            Assert.Same(first, second);
            Assert.Single(app.Window.GetVisualDescendants().OfType<SettingsPage>());
        }, TestContext.Current.CancellationToken);
    }
}
