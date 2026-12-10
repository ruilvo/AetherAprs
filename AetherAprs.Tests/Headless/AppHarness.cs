// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Data;
using AetherAprs.Factories;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Startup;
using AetherAprs.ViewModels;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;

using Microsoft.Extensions.DependencyInjection;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// A running application in a headless window: the shipped container, the shipped
/// startup sequence and the shipped shell, driven through the input pipeline.
/// </summary>
/// <remarks>
/// <para>
/// Every gesture here goes through Avalonia's real input route (pointer and keyboard
/// events dispatched into the visual tree), so a test exercises the same bindings,
/// commands and templates a finger does. Assertions then read the visual tree or the
/// files the application wrote, never a substitute.
/// </para>
/// <para>
/// Avalonia allows one <see cref="Application"/> per process, so the application is
/// shared but each harness owns its own container and window. That keeps tests
/// independent without pretending the process restarted.
/// </para>
/// </remarks>
internal sealed class AppHarness : IAsyncDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);

    private AppHarness(
        IServiceProvider services,
        HeadlessBootData data,
        StartupReport report,
        Window window,
        MainViewModel shell)
    {
        Services = services;
        Data = data;
        Report = report;
        Window = window;
        Shell = shell;
    }

    public IServiceProvider Services { get; }

    public HeadlessBootData Data { get; }

    public StartupReport Report { get; }

    public Window Window { get; }

    public MainViewModel Shell { get; }

    /// <summary>Gets the directory that holds the settings file and the database.</summary>
    public string DataDirectory => Data.Directory;

    /// <summary>
    /// The settings document the Android package ships as an asset.
    /// </summary>
    public const string DefaultSettings = """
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

    /// <summary>
    /// Boots the application and shows its shell.
    /// </summary>
    /// <param name="settingsJson">The settings document to seed the data directory with.</param>
    public static async Task<AppHarness> StartAsync(string settingsJson)
    {
        return await StartAsync(HeadlessBootData.Create(settingsJson));
    }

    /// <summary>
    /// Boots the application over an existing data directory and shows its shell.
    /// </summary>
    public static async Task<AppHarness> StartAsync(HeadlessBootData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        // The shipped composition root: no test-only registration, so a service the
        // platform forgets to register fails here exactly as it would on a device.
        IServiceProvider services = ServiceProviderFactory.CreateServiceProvider(
            data,
            _ => { },
            overrides => overrides.Replace<ISecretProtector, PlaintextSecretProtector>());

        services.GetRequiredService<AppSavedDataInitializer>().Initialize();

        // A headless host has no window, so nothing opens the permission prompt gate.
        // Open it now: the NoOp service answers every kind instantly, so the burst
        // completes in the same step as it would on a device that already has an activity.
        services.GetRequiredService<HostPermissionPromptGate>().Open();

        StartupReport report = await services.GetRequiredService<IApplicationStartup>()
            .RunAsync(CancellationToken.None)
            .WaitAsync(StartupTimeout);

        MainViewModel shell = services.GetRequiredService<MainViewModel>();
        Window window = new()
        {
            Width = 420,
            Height = 900,
            Content = new AetherAprs.Views.MainView { DataContext = shell }
        };
        window.Show();

        AppHarness harness = new(services, data, report, window, shell);
        harness.Settle();
        return harness;
    }

    /// <summary>Lets queued layout and render work finish.</summary>
    public void Settle()
    {
        HeadlessUi.Settle();
        Window.UpdateLayout();
        HeadlessUi.Settle();
    }

    /// <summary>
    /// Lets queued work finish, including continuations the page started.
    /// </summary>
    /// <remarks>
    /// A command that posts its work back to the UI thread completes after the tap
    /// returns, so an assertion made immediately afterwards can observe the state from
    /// before the command ran. This drains the dispatcher a few times to let those
    /// continuations land.
    /// </remarks>
    public async Task WaitForIdleAsync()
    {
        for (int pass = 0; pass < 10; pass++)
        {
            Settle();
            await Task.Delay(20);
        }

        Settle();
    }

    /// <summary>
    /// Taps the tab whose header carries <paramref name="header"/>.
    /// </summary>
    /// <param name="header">The header text, as the shell renders it.</param>
    public void TapTab(string header) => TapText(header);

    /// <summary>
    /// Taps the first visible control whose text is exactly <paramref name="text"/>.
    /// </summary>
    /// <remarks>
    /// Tapping the label rather than the containing button is deliberate: the event
    /// bubbles to the button, so the tap only succeeds if the control is really in the
    /// visual tree, really hit-testable and really wired to the command.
    /// </remarks>
    public void TapText(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        TextBlock target = FindVisibleTextBlock(text)
            ?? throw new InvalidOperationException($"{DescribeTree()}No visible text '{text}'.");

        Tap(target);
    }

    /// <summary>Sends a pointer press and release at the centre of a control.</summary>
    public void Tap(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);

        // A control scrolled out of the viewport has bounds that translate outside the
        // window, so the event would miss the target. Bring it into view first.
        control.BringIntoView();
        Settle();
        Window.UpdateLayout();
        Settle();

        Point? centre = CentreOf(control);
        if (centre is not { } point)
        {
            throw new InvalidOperationException($"{DescribeTree()}The control is not laid out, so it cannot be tapped.");
        }

        bool inWindow = point.X >= 0 && point.X <= Window.Bounds.Width
                        && point.Y >= 0 && point.Y <= Window.Bounds.Height;
        if (!inWindow)
        {
            throw new InvalidOperationException(
                $"{DescribeTree()}Control centre {point} is outside the window {Window.Bounds.Size} " +
                "after BringIntoView — the scroll offset may not have committed yet.");
        }

        Window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        Window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Settle();
    }

    /// <summary>
    /// Clicks a text box, selects what it holds and types <paramref name="value"/>,
    /// exactly as an operator editing the field would.
    /// </summary>
    public void ReplaceText(TextBox textBox, string value)
    {
        ArgumentNullException.ThrowIfNull(textBox);
        ArgumentNullException.ThrowIfNull(value);

        Tap(textBox);
        textBox.Focus();
        textBox.SelectAll();
        Settle();

        if (value.Length == 0)
        {
            // KeyTextInput("") sends no key events, so the selection is never deleted.
            // Setting Text directly triggers the ViewModel binding the same way a real
            // delete key would, and the TextBox then reflects the cleared state.
            textBox.Text = string.Empty;
        }
        else
        {
            Window.KeyTextInput(value);
        }

        Settle();
    }

    /// <summary>Finds the text box with <paramref name="name"/> anywhere in the page.</summary>
    public T FindTextBox<T>(string name)
        where T : TextBox =>
        Window.GetVisualDescendants().OfType<T>().FirstOrDefault(control => control.Name == name)
            ?? throw new InvalidOperationException($"{DescribeTree()}No {typeof(T).Name} named '{name}'.");

    /// <summary>Finds a named control anywhere in the shell.</summary>
    public T Find<T>(string name)
        where T : Control =>
        Window.GetVisualDescendants().OfType<T>().FirstOrDefault(control => control.Name == name)
        ?? throw new InvalidOperationException($"{DescribeTree()}No {typeof(T).Name} named '{name}'.");

    /// <summary>Finds the first rendered instance of a page type.</summary>
    public T FindPage<T>()
        where T : Control =>
        Window.GetVisualDescendants().OfType<T>().FirstOrDefault()
        ?? throw new InvalidOperationException($"{DescribeTree()}The page {typeof(T).Name} is not rendered.");

    /// <summary>Finds the first visible text block carrying <paramref name="text"/>.</summary>
    public TextBlock? FindVisibleTextBlock(string text) =>
        Window.GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault(block => block.IsVisible
                && block.IsEffectivelyVisible
                && string.Equals(block.Text, text, StringComparison.Ordinal));

    /// <summary>
    /// Taps the page's back affordance: the button that carries the localized
    /// <c>Back</c> accessible name.
    /// </summary>
    /// <remarks>
    /// The control is identified the way a screen reader identifies it rather than by
    /// its position, so a page that reorders its header does not silently point this at
    /// a different action.
    /// </remarks>
    public void TapBack()
    {
        string back = AetherAprs.Localization.Strings.Get("Back");
        TapNamedButton(back);
    }

    /// <summary>
    /// Taps the visible button whose accessible name is <paramref name="name"/>.
    /// </summary>
    /// <remarks>
    /// Icon-only buttons carry no text, so the accessible name is the only stable way to
    /// reach them. It is also what a screen reader announces, which keeps the test
    /// pointed at the control an operator would recognise.
    /// </remarks>
    public void TapNamedButton(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Button target = Window.GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(button => button.IsEffectivelyVisible
                && string.Equals(
                    Avalonia.Automation.AutomationProperties.GetName(button),
                    name,
                    StringComparison.Ordinal))
            ?? throw new InvalidOperationException(
                $"{DescribeTree()}No visible button named '{name}'.");

        Tap(target);
    }

    /// <summary>Reads a line of the settings file the application persists.</summary>
    public string ReadSettingsFile()
    {
        string path = System.IO.Path.Combine(DataDirectory, "appsettings.json");
        return System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : string.Empty;
    }

    /// <summary>
    /// Describes the rendered tree, so a missing control reports what is on screen
    /// instead of only what was looked for.
    /// </summary>
    public string DescribeTree()
    {
        List<string> lines = [.. Window.GetVisualDescendants()
            .OfType<TextBlock>()
            .Where(block => block.IsVisible && !string.IsNullOrWhiteSpace(block.Text))
            .Select(block => $"  '{block.Text}'")
            .Take(40)];

        return lines.Count == 0
            ? "The window rendered no text. "
            : $"The window rendered:{Environment.NewLine}{string.Join(Environment.NewLine, lines)}{Environment.NewLine}";
    }

    private Point? CentreOf(Control control)
    {
        if (control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
        {
            return null;
        }

        Point centre = new(control.Bounds.Width / 2, control.Bounds.Height / 2);
        return control.TranslatePoint(centre, Window);
    }

    public async ValueTask DisposeAsync()
    {
        Window.Close();
        HeadlessUi.Settle();

        // The DI container's DisposeAsync iterates singletons. Services that have
        // background loops schedule their stop-and-drain continuations through the
        // threadpool; awaiting them from the Avalonia UI thread would queue those
        // continuations back to the dispatcher, which is idle and never pumps them.
        // Running the disposal on the threadpool breaks that cycle. The await here
        // has ConfigureAwait(false) so the continuation after disposal does not
        // attempt to resume on the Avalonia dispatcher either.
        await Task.Run(async () =>
        {
            if (Services is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (Services is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }).ConfigureAwait(false);

        Data.Dispose();
    }
}
