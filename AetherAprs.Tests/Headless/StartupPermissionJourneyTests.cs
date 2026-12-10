// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Factories;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Startup;

using Microsoft.Extensions.DependencyInjection;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Runs the real startup sequence over a real container and counts the permission
/// prompts the whole sequence produces, not what one type produces.
/// </summary>
/// <remarks>
/// A per-type test cannot see this: the burst covers every kind, and separate startup
/// steps used to prompt for location and background location again. Only running the
/// sequence shows that the operator would answer the same dialog twice.
/// </remarks>
[Collection(HeadlessUiCollection.Name)]
public sealed class StartupPermissionJourneyTests
{
    [Fact]
    public async Task Startup_AsksForEachPermissionExactlyOnce()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            using HeadlessBootData data = HeadlessBootData.Create(AppHarness.DefaultSettings);

            IServiceProvider services = ServiceProviderFactory.CreateServiceProvider(
                data,
                _ => { },
                overrides => overrides.Replace<IPermissionService, RecordingPermissionService>());

            services.GetRequiredService<AetherAprs.Data.AppSavedDataInitializer>().Initialize();

            // This test is a headless host: open the gate so the burst can run, then
            // record what it asked.
            services.GetRequiredService<HostPermissionPromptGate>().Open();

            StartupReport report = await services.GetRequiredService<IApplicationStartup>()
                .RunAsync(CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Null(report.Failure);

            // The override builds its own instance, so the recording instance is the one
            // the container holds - not a local variable the container never saw.
            RecordingPermissionService permissions =
                Assert.IsType<RecordingPermissionService>(services.GetRequiredService<IPermissionService>());

            // Every kind once: a duplicate is a dialog the operator answers twice.
            string[] duplicates = [.. permissions.Requested
                .GroupBy(kind => kind)
                .Where(group => group.Count() > 1)
                .Select(group => $"{group.Key} x{group.Count()}")];
            Assert.True(
                duplicates.Length == 0,
                $"Startup asked for the same permission more than once: {string.Join(", ", duplicates)}.");

            Assert.Equal(
                Enum.GetValues<PermissionKind>().Order(),
                permissions.Requested.Distinct().Order());

            // Dispose off the UI thread: see AppHarness.DisposeAsync for why.
            await Task.Run(async () =>
            {
                if (services is IAsyncDisposable asyncDisposable)
                {
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                }
                else if (services is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }).ConfigureAwait(false);
        }, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Grants every request and records the order they arrived in.
    /// </summary>
    /// <remarks>
    /// A real type rather than a substitute because the container is replaced by type:
    /// the override protocol asks for an implementation, not an instance.
    /// </remarks>
    private sealed class RecordingPermissionService : IPermissionService
    {
        private readonly List<PermissionKind> _requested = [];

        public IReadOnlyList<PermissionKind> Requested => _requested;

        public Task<PermissionRequestResult> RequestAsync(
            PermissionKind kind,
            CancellationToken cancellationToken = default)
        {
            _requested.Add(kind);
            return Task.FromResult(PermissionRequestResult.Granted(kind));
        }

        public PermissionGrant Read(PermissionKind kind) => PermissionGrant.Granted;

        public Task<bool> OpenApplicationSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}
