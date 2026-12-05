// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Services.Ports;
using AetherAprs.ViewModels.Pages;
using AetherAprs.Views.Pages;

using Avalonia.Controls;
using Avalonia.VisualTree;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Creates a port through the shipped form and reads it back from the service, so the
/// whole path is covered: control to view model, view model to service, service to the
/// database, and back out again.
/// </summary>
/// <remarks>
/// This is the first journey that writes durable state through the UI, which is why it
/// asserts on the store rather than only on the page.
/// </remarks>
public sealed class AppPortsIntegrationTests
{
    [Fact]
    public async Task AddingAPort_FromThePortsPage_OpensTheForm()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Ports");
            app.FindPage<PortsPage>();

            Assert.True(app.Shell.IsOverlayVisible is false);

            app.TapNamedButton(AetherAprs.Localization.Strings.Get("AddPort"));

            AddEditPortPage form = app.FindPage<AddEditPortPage>();
            Assert.True(app.Shell.IsOverlayVisible);

            AddEditPortViewModel viewModel = Assert.IsType<AddEditPortViewModel>(form.DataContext);

            // A new port is offered every type the build supports, and starts on the one
            // that needs no hardware.
            Assert.Equal(PortType.AprsIs, viewModel.SelectedPortSettingsType);
            Assert.Contains(PortType.Kiss, viewModel.PortTypes);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SavingANewPort_PersistsItAndReturnsToTheList()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Ports");
            app.TapNamedButton(AetherAprs.Localization.Strings.Get("AddPort"));

            AddEditPortPage form = app.FindPage<AddEditPortPage>();
            AddEditPortViewModel viewModel = Assert.IsType<AddEditPortViewModel>(form.DataContext);

            IPortService ports = app.Services.GetRequiredService<IPortService>();
            int before = ports.Ports.Count;

            app.ReplaceText(FindTextBoxBoundTo(form, nameof(AddEditPortViewModel.Name)), "Test APRS-IS");

            app.TapText(AetherAprs.Localization.Strings.Get("Save"));
            await app.WaitForIdleAsync();

            // The store is the proof: a save that only updated the page would leave this
            // unchanged.
            Assert.Equal(before + 1, ports.Ports.Count);
            Assert.Contains(ports.Ports, port => port.Name == "Test APRS-IS");

            // Saving closes the form and shows the list again.
            Assert.False(app.Shell.IsOverlayVisible);
            app.FindPage<PortsPage>();
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ASavedPort_SurvivesTheNextStart()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            using AppHarness first = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            first.TapTab("Ports");
            first.TapNamedButton(AetherAprs.Localization.Strings.Get("AddPort"));

            AddEditPortPage form = first.FindPage<AddEditPortPage>();
            first.ReplaceText(
                FindTextBoxBoundTo(form, nameof(AddEditPortViewModel.Name)),
                "Persisted port");
            first.TapText(AetherAprs.Localization.Strings.Get("Save"));
            await first.WaitForIdleAsync();

            // A second boot reads the database the first one wrote. The window of the
            // first harness is closed because a headless session tolerates one active top
            // level at a time.
            first.Window.Close();
            HeadlessUi.Settle();

            using AppHarness second = await AppHarness.StartAsync(
                HeadlessBootData.Create(first.ReadSettingsFile()));

            IPortService ports = second.Services.GetRequiredService<IPortService>();
            Assert.Contains(ports.Ports, port => port.Name == "Persisted port");
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnEmptyName_IsRejectedAndNothingIsWritten()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Ports");
            app.TapNamedButton(AetherAprs.Localization.Strings.Get("AddPort"));

            AddEditPortPage form = app.FindPage<AddEditPortPage>();
            AddEditPortViewModel viewModel = Assert.IsType<AddEditPortViewModel>(form.DataContext);

            IPortService ports = app.Services.GetRequiredService<IPortService>();
            int before = ports.Ports.Count;

            app.ReplaceText(FindTextBoxBoundTo(form, nameof(AddEditPortViewModel.Name)), string.Empty);
            app.TapText(AetherAprs.Localization.Strings.Get("Save"));
            await app.WaitForIdleAsync();

            // The form reports the problem and stays open; nothing reaches the store.
            Assert.Equal(before, ports.Ports.Count);
            Assert.False(string.IsNullOrWhiteSpace(viewModel.SaveErrorText));
            Assert.True(app.Shell.IsOverlayVisible);
        }, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Finds the text box whose text is bound to <paramref name="property"/>.
    /// </summary>
    private static TextBox FindTextBoxBoundTo(AddEditPortPage page, string property)
    {
        TextBox[] boxes = [.. page.GetVisualDescendants().OfType<TextBox>()];
        TextBox? match = boxes.FirstOrDefault(box =>
            Avalonia.Data.BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)
                is { } expression
                && expression.ToString()!.Contains(property, StringComparison.Ordinal));

        return match
            ?? throw new InvalidOperationException(
                $"No TextBox bound to {property}. Found {boxes.Length} text boxes.");
    }
}
