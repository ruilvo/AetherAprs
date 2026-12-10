// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Data;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Maintenance;
using AetherAprs.Services.Messaging;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Services.Startup;
using AetherAprs.ViewModels.Pages;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AetherAprs.Factories;

/// <summary>
/// Composes the ordered application startup sequence from the configured services.
/// </summary>
/// <remarks>
/// This is the only place that knows the order. Each step resolves its own
/// dependencies, so a step can be reordered, made optional or removed without
/// changing the services it drives.
/// </remarks>
internal static class StartupStepFactory
{
    private const string PermissionLoggerCategory = "AetherAprs.Services.Startup.Permissions";

    /// <summary>
    /// Builds the startup steps for a configured service provider.
    /// </summary>
    /// <param name="services">The application services.</param>
    /// <returns>The steps in the order they must run.</returns>
    internal static IReadOnlyList<StartupStep> Create(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return
        [
            // The schema must exist before anything reads configuration or history.
            new StartupStep("database", _ =>
            {
                services.GetRequiredService<AppSavedDataInitializer>().Initialize();
                return Task.CompletedTask;
            }),

            // Resolving the adapter loads and validates the settings file; reading
            // Current surfaces a load failure as this step's failure.
            new StartupStep("settings", cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Resolving the adapter loads and validates the settings file;
                // reading Current surfaces a load failure as this step's failure.
                _ = services.GetRequiredService<IConfigurationService>().Current;
                return Task.CompletedTask;
            }),

            // Port configuration comes from the database the first step prepared.
            new StartupStep("ports", cancellationToken =>
                services.GetRequiredService<IPortService>().InitializeAsync(cancellationToken)),

            // Conversations must be loaded from the database before the UI can show
            // them, and before any consumer could deliver a reply that creates a
            // thread. Without this step a restart left the Messages tab empty even
            // though the messages were durable in the store.
            new StartupStep("messages", cancellationToken =>
                services.GetRequiredService<IMessageService>().InitializeAsync(cancellationToken)),

            // Every runtime permission is asked for here, once, at launch. Android shows
            // one dialog at a time, so this is the only moment the operator sees them as
            // a single request; prompting later turns a permission into an interruption
            // in the middle of an action. The burst is not derived from the configured
            // ports: the map needs location before any port exists.
            //
            // The burst itself waits for IPermissionPromptGate, which the composition
            // root opens once these non-interactive steps have run and the platform opens
            // as soon as its window can host a dialog.
            //
            // Optional: a denied permission degrades the feature that needs it, it does
            // not stop the application.
            new StartupStep("permissions", cancellationToken =>
                RequestStartupPermissionsAsync(services, cancellationToken), isRequired: false),

            // The burst above already asked for location and background location, so
            // this step starts tracking without prompting again. Before the burst
            // covered every permission, this step was where location was asked for, and
            // keeping requestPermission: true here would show the operator the same
            // dialog a second time on every launch.
            new StartupStep("location", cancellationToken =>
                StartLocationTrackingAsync(services, cancellationToken), isRequired: false),

            // Deferred retention work, so it never competes with the steps above.
            new StartupStep("maintenance", cancellationToken =>
                services.GetRequiredService<IDatabaseMaintenanceWorker>().StartAsync(cancellationToken),
                isRequired: false),

            // Free-space observation is optional: a platform that cannot report
            // it reports unknown, and nothing depends on the sample succeeding.
            new StartupStep("storage", cancellationToken =>
                StartStorageHealthAsync(services, cancellationToken),
                isRequired: false),

            // Ingest and forwarding consumers must be draining before any port can
            // deliver a packet or a stored packet needs forwarding.
            new StartupStep("consumers", cancellationToken =>
                StartConsumersAsync(services, cancellationToken)),

            // Last: arming starts connecting ports.
            new StartupStep("sessions", cancellationToken =>
                services.GetRequiredService<SessionStartup>().StartAsync(cancellationToken))
        ];
    }

    private static async Task StartConsumersAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await services.GetRequiredService<IPacketIngestPipeline>()
            .StartAsync(cancellationToken)
            .ConfigureAwait(false);
        await services.GetRequiredService<IDigipeatRouter>()
            .StartAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static Task StartStorageHealthAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        // The packet store is the only writer that can notice a full volume
        // between samples, so the monitor watches it as well as its own timer.
        if (services.GetRequiredService<IStorageHealthMonitor>() is StorageHealthMonitor monitor)
        {
            monitor.Observe(services.GetRequiredService<IPacketStorageService>());
        }

        return services.GetRequiredService<IStorageHealthMonitor>().StartAsync(cancellationToken);
    }

    private static Task RequestStartupPermissionsAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        StartupPermissions.RequestAsync(
            services.GetRequiredService<IPermissionService>(),
            services.GetRequiredService<IPermissionPromptGate>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(PermissionLoggerCategory),
            cancellationToken,
            services.GetService<IPermissionAttentionReporter>());

    private static async Task StartLocationTrackingAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await services.GetRequiredService<HomeViewModel>()
            .StartLocationTrackingAsync(requestPermission: false)
            .ConfigureAwait(false);
    }
}
