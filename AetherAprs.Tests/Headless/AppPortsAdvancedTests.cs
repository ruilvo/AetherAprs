// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Localization;
using AetherAprs.Services.Ports;
using AetherAprs.ViewModels.Components;
using AetherAprs.ViewModels.Pages;
using AetherAprs.Views.Pages;

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Additional integration tests for the port editor and management,
/// focusing on edge cases the basic journey tests do not cover.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class AppPortsAdvancedTests
{
    [Fact]
    public async Task AddingTwoPorts_StoresTwoDistinctPorts()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Ports");

            // First port
            app.TapNamedButton(Strings.Get("AddPort"));
            app.FindPage<AddEditPortPage>();
            app.ReplaceText(app.Find<TextBox>("NameBox"), "First APRS-IS");
            app.TapText(Strings.Get("Save"));
            await app.WaitForIdleAsync();

            // Second port with a different type
            app.TapNamedButton(Strings.Get("AddPort"));
            AddEditPortPage form2 = app.FindPage<AddEditPortPage>();
            AddEditPortViewModel vm2 = Assert.IsType<AddEditPortViewModel>(form2.DataContext);
            vm2.SelectedPortSettingsType = PortType.Kiss;
            app.ReplaceText(app.Find<TextBox>("NameBox"), "KISS USB");
            app.TapText(Strings.Get("Save"));
            await app.WaitForIdleAsync();

            IPortService ports = app.Services.GetRequiredService<IPortService>();
            Assert.Equal(2, ports.Ports.Count);
            Assert.Contains(ports.Ports, p => p.Name == "First APRS-IS");
            Assert.Contains(ports.Ports, p => p.Name == "KISS USB");
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task EditingAPort_RenamesItWithoutCreatingDuplicate()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Ports");
            app.TapNamedButton(Strings.Get("AddPort"));

            app.FindPage<AddEditPortPage>();
            app.ReplaceText(app.Find<TextBox>("NameBox"), "Original Name");
            app.TapText(Strings.Get("Save"));
            await app.WaitForIdleAsync();

            IPortService ports = app.Services.GetRequiredService<IPortService>();
            Assert.Single(ports.Ports);
            Guid portId = ports.Ports[0].Id;

            // Open the edit form via the ViewModel's command (the port card renders
            // in a scroll list; the UI-level tap path is exercised by the basic tests).
            PortsViewModel portsVm = app.Shell.PortsViewModel;
            PortItemViewModel portItem = Assert.Single(portsVm.PortItems);
            portsVm.OnEditPort(portItem);
            app.Settle();

            AddEditPortPage editForm = app.FindPage<AddEditPortPage>();
            AddEditPortViewModel editVm = Assert.IsType<AddEditPortViewModel>(editForm.DataContext);

            // The form loads the saved name.
            Assert.Equal("Original Name", editVm.Name);

            app.ReplaceText(app.Find<TextBox>("NameBox"), "Renamed Port");
            app.TapText(Strings.Get("Save"));
            await app.WaitForIdleAsync();

            // Same port count, same id, new name.
            Assert.Single(ports.Ports);
            Assert.Equal(portId, ports.Ports[0].Id);
            Assert.Equal("Renamed Port", ports.Ports[0].Name);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task DeletingAPort_WithConfirmation_RemovesIt()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Ports");
            app.TapNamedButton(Strings.Get("AddPort"));

            app.FindPage<AddEditPortPage>();
            app.ReplaceText(app.Find<TextBox>("NameBox"), "To Delete");
            app.TapText(Strings.Get("Save"));
            await app.WaitForIdleAsync();

            IPortService ports = app.Services.GetRequiredService<IPortService>();
            Assert.Single(ports.Ports);

            // Trigger the delete command on the port item view model.
            PortsViewModel portsVm = app.Shell.PortsViewModel;
            PortItemViewModel portItem = Assert.Single(portsVm.PortItems);
            portItem.DeleteCommand.Execute(portItem);
            app.Settle();

            // The DialogHostConfirmationService shows a dialog inside the window's
            // DialogHost overlay. Find the "Confirm" button and click it.
            Button confirm = app.Window.GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(b =>
                    AutomationProperties.GetName(b) == Strings.Get("Confirm")
                    || (b.Content is string s && s == Strings.Get("Confirm")))
                ?? throw new InvalidOperationException($"{app.DescribeTree()}Delete confirmation dialog did not appear.");

            confirm.Command!.Execute(confirm.CommandParameter);
            await app.WaitForIdleAsync();

            Assert.Empty(ports.Ports);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PortsEmptyState_IsShownWhenNoPorts()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Ports");
            app.FindPage<PortsPage>();

            string emptyText = Strings.Get("PortsEmptyState");
            bool found = app.Window.GetVisualDescendants()
                .OfType<TextBlock>()
                .Any(tb => tb.IsVisible && tb.Text == emptyText);
            Assert.True(found, $"Expected the empty-state text '{emptyText}' to be visible.");
        }, TestContext.Current.CancellationToken);
    }
}
