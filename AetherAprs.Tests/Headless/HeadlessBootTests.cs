// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration.Settings;
using AetherAprs.Data;
using AetherAprs.Factories;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Startup;
using AetherAprs.ViewModels;

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Boots the real application the way a device does: the production container, the
/// production startup steps, and the real <c>MainView</c> laid out in a headless window.
/// </summary>
/// <remarks>
/// The process-alive smoke test that used to guard releases could not fail when startup
/// broke, because <c>App.RunStartupAsync</c> swallows every failure and logs it. These
/// tests assert on what actually happened instead: the <see cref="StartupReport"/> in
/// full, the resolved services, and the visual tree the operator would see.
/// </remarks>
[Collection(HeadlessUiCollection.Name)]
public sealed class HeadlessBootTests
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Startup_RunsEveryStepToCompletion()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using BootFixture boot = await BootFixture.StartAsync(HeadlessBootData.Create(ShippedSettings()));

            StartupReport report = boot.Report;

            Assert.False(report.WasCancelled, "startup must not be cancelled during a boot test");
            Assert.True(
                report.Failure is null,
                report.Failure is null
                    ? "startup failed"
                    : $"startup stopped at '{report.Failure.Name}': {report.Failure.Error}");

            string[] incomplete = [.. report.Steps
                .Where(step => !step.Succeeded)
                .Select(step => $"{step.Name}={step.Outcome}")];
            Assert.Empty(incomplete);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Startup_CreatesTheDatabaseAndTheSettingsFile()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using BootFixture boot = await BootFixture.StartAsync(HeadlessBootData.Create(ShippedSettings()));

            string[] names = [.. boot.Data.GetFileNames().Select(System.IO.Path.GetFileName)!];
            Assert.Contains(AppDbContext.DatabaseFileName, names);
            Assert.Contains("appsettings.json", names);

            // The database is a real SQLite file, not a zero-byte placeholder: the
            // migrations step is what proves the schema exists.
            string databasePath = System.IO.Path.Combine(boot.DataDirectory, AppDbContext.DatabaseFileName);
            Assert.True(new System.IO.FileInfo(databasePath).Length > 0, "the seeded database must have content");
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MainView_BindsTheShellAndShowsTheHomeTab()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using BootFixture boot = await BootFixture.StartAsync(HeadlessBootData.Create(ShippedSettings()));
            MainViewModel shell = boot.Services.GetRequiredService<MainViewModel>();

            Window window = new() { Width = 420, Height = 900, Content = new AetherAprs.Views.MainView { DataContext = shell } };
            window.Show();
            HeadlessUi.Settle();
            window.UpdateLayout();
            HeadlessUi.Settle();

            Assert.Same(shell, window.Content is Control control ? control.DataContext : null);
            Assert.Equal(0, shell.SelectedTabIndex);
            Assert.False(shell.IsOverlayVisible);

            // The tab strip is populated from the data template, so a missing view
            // registration renders the "missing view" placeholder instead of failing.
            string[] missingViewPlaceholders = [.. window.GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(text => text.Text)
                .Where(text => text is not null && text.Contains("missing", StringComparison.OrdinalIgnoreCase))!];
            Assert.Empty(missingViewPlaceholders);

            window.Close();
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task NewerSettingsSchema_BootsReadOnlyWithoutOverwritingTheFile()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            using HeadlessBootData data = HeadlessBootData.CreateWithNewerSettingsSchema(
                SettingsSchema.CurrentVersion + 1);

            await using BootFixture boot = await BootFixture.StartAsync(data);

            ConfigurationService configuration =
                Assert.IsType<ConfigurationService>(boot.Services.GetRequiredService<IConfigurationService>());

            // A newer file must be loaded read-only rather than migrated backwards:
            // the downgrade path must never destroy settings the newer build wrote.
            Assert.True(configuration.IsReadOnly, "a newer settings schema must make the adapter read-only");
            Assert.False(boot.Report.WasCancelled);
            Assert.Null(boot.Report.Failure);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CorruptSettingsFile_IsQuarantinedAndStartupStillCompletes()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            using HeadlessBootData data = HeadlessBootData.Create("{ this is not json");

            await using BootFixture boot = await BootFixture.StartAsync(data);

            Assert.Null(boot.Report.Failure);
            Assert.Null(boot.Report.Failure?.Error);

            // The unreadable file is preserved under a backup name instead of being
            // silently replaced, so an operator can recover what they had.
            string[] names = [.. boot.Data.GetFileNames().Select(System.IO.Path.GetFileName)!];
            Assert.Contains(names, name => name!.Contains("appsettings.json", StringComparison.Ordinal)
                && name != "appsettings.json");
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ShippedAppXaml_LoadsEveryStyleItReferences()
    {
        await HeadlessUi.RunAsync(() =>
        {
            // App.Initialize loads App.axaml, which pulls in MaterialTheme, the
            // DialogHost/Snackbar/MaterialIcon styles and the three application style
            // sheets. A missing resource there crashes the process before any service
            // starts, so the shipped document is parsed here instead of on a device.
            AetherAprs.App app = new();
            app.Initialize();

            Assert.NotEmpty(app.Styles);
            Assert.Single(app.DataTemplates.OfType<AetherAprs.ViewLocator>());
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ShippedSettingsFile_LoadsWithoutBeingQuarantinedOrMigratedAway()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            // The file the Android package extracts from its assets is the one every
            // device loads first. A settings property renamed without a migration, or a
            // document that no longer parses, would quarantine it on a fresh install.
            string shipped = ReadShippedSettingsFile();

            using HeadlessBootData data = HeadlessBootData.Create(shipped);
            await using BootFixture boot = await BootFixture.StartAsync(data);

            ConfigurationService configuration =
                Assert.IsType<ConfigurationService>(boot.Services.GetRequiredService<IConfigurationService>());

            Assert.False(configuration.IsReadOnly);
            Assert.Null(boot.Report.Failure);
            Assert.True(boot.Report.Succeeded, "the shipped settings document must boot the whole sequence");
        }, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Reads the settings asset exactly as the Android project links it into the APK.
    /// </summary>
    private static string ReadShippedSettingsFile()
    {
        string path = System.IO.Path.Combine(
            AetherAprs.Tests.Architecture.SourceScanner.FindRepositoryRoot(),
            "AetherAprs",
            "appsettings.json");
        Assert.True(System.IO.File.Exists(path), $"The shipped settings file is missing at {path}.");
        return System.IO.File.ReadAllText(path);
    }

    /// <summary>
    /// The settings document the Android package ships as an asset.
    /// </summary>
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

    /// <summary>
    /// Owns one booted application: the container, the startup report and the data
    /// directory, disposed in the order the process would release them.
    /// </summary>
    private sealed class BootFixture : IAsyncDisposable
    {
        private BootFixture(IServiceProvider services, HeadlessBootData data, StartupReport report)
        {
            Services = services;
            Data = data;
            Report = report;
        }

        public IServiceProvider Services { get; }

        public HeadlessBootData Data { get; }

        public StartupReport Report { get; }

        public string DataDirectory => Data.Directory;

        public static async Task<BootFixture> StartAsync(HeadlessBootData data)
        {
            ArgumentNullException.ThrowIfNull(data);

            // The composition root is the shipped one: no test-only registration,
            // so a service the platform forgets to register still fails here.
            IServiceProvider services = ServiceProviderFactory.CreateServiceProvider(
                data,
                _ => { },
                overrides => overrides.Replace<ISecretProtector, PlaintextSecretProtector>());

            services.GetRequiredService<AppSavedDataInitializer>().Initialize();

            // Open the gate: a headless host has no activity window, so nothing else
            // would open it, and the burst would wait up to its full budget.
            services.GetRequiredService<HostPermissionPromptGate>().Open();

            StartupReport report = await services.GetRequiredService<IApplicationStartup>()
                .RunAsync(CancellationToken.None)
                .WaitAsync(StartupTimeout);

            return new BootFixture(services, data, report);
        }

        public async ValueTask DisposeAsync()
        {
            // Run off the Avalonia UI thread: service DisposeAsync implementations
            // schedule continuations through the threadpool. Awaiting them from the
            // dispatcher thread would queue those continuations back to the dispatcher,
            // which is idle inside RunAsync and never pumps them, causing a deadlock.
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
        }
    }
}
