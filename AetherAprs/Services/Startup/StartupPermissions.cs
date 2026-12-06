// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Platform;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Startup;

/// <summary>
/// Asks for every runtime permission the application can use, once, at launch.
/// </summary>
/// <remarks>
/// <para>
/// The burst is deliberately not derived from the configured ports. It was, and that
/// made a first launch prompt for nothing: a fresh install has no enabled port, so the
/// union of their requirements was empty, while the map needed location from the first
/// frame and every port needs the notification permission as soon as it runs. Gating
/// the prompt on what happens to be enabled also meant the operator had to configure a
/// port before the application would ask for the permission that port needs.
/// </para>
/// <para>
/// Asking everything up front has a second, larger benefit: Android shows one dialog at
/// a time, so a burst at launch is the only moment the operator sees them as one
/// request. Leaving a permission for later turns it into an interruption in the middle
/// of an action.
/// </para>
/// <para>
/// <see cref="PermissionKind.BatteryOptimization"/> is included: it is a settings
/// intent rather than a runtime grant, and it is the permission that keeps location
/// tracking alive in the background.
/// </para>
/// </remarks>
internal static class StartupPermissions
{
    /// <summary>
    /// Every permission the application can use, in the order it should be asked.
    /// </summary>
    /// <remarks>
    /// The order is the one an operator can reason about: what the application is,
    /// then the hardware it talks to, then where it is, then the background and
    /// battery relaxations that only make sense once the foreground ones are answered.
    /// </remarks>
    internal static readonly IReadOnlyList<PermissionKind> AllRequestedKinds =
    [
        PermissionKind.Notifications,
        PermissionKind.Bluetooth,
        PermissionKind.Audio,
        PermissionKind.Location,
        PermissionKind.BackgroundLocation,
        PermissionKind.BatteryOptimization
    ];

    /// <summary>
    /// Requests every permission the application can use.
    /// </summary>
    /// <param name="permissions">The platform permission adapter.</param>
    /// <param name="logger">The logger for denied permissions.</param>
    /// <param name="cancellationToken">Cancels between prompts.</param>
    /// <param name="attention">
    /// Collects the outcomes that still need the operator, so a page can show them
    /// and offer the settings shortcut.
    /// </param>
    public static async Task RequestAsync(
        IPermissionService permissions,
        ILogger logger,
        CancellationToken cancellationToken,
        IPermissionAttentionReporter? attention = null)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(logger);

        foreach (PermissionKind kind in AllRequestedKinds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            PermissionRequestResult result = await permissions.RequestAsync(kind, cancellationToken).ConfigureAwait(false);
            attention?.Report(result);
            LogOutcome(logger, result, Consequence(kind));
        }
    }

    /// <summary>
    /// What the operator loses while <paramref name="kind"/> is not granted.
    /// </summary>
    private static string Consequence(PermissionKind kind) => kind switch
    {
        PermissionKind.Notifications => "a running port may not be allowed to stay in the background",
        PermissionKind.Bluetooth => "Bluetooth ports cannot connect",
        PermissionKind.Audio => "AFSK ports cannot transmit",
        PermissionKind.Location => "the map cannot show where the station is",
        PermissionKind.BackgroundLocation => "location stops updating while the application is not open",
        PermissionKind.BatteryOptimization => "location tracking may be deferred in the background",
        _ => throw new ArgumentOutOfRangeException(
            nameof(kind),
            kind,
            "The permission has no described consequence.")
    };

    /// <summary>
    /// Records one outcome, keeping the operator's data out of the log.
    /// </summary>
    private static void LogOutcome(ILogger logger, PermissionRequestResult result, string consequence)
    {
        switch (result.Outcome)
        {
            case PermissionOutcome.Granted:
                return;

            case PermissionOutcome.Denied:
                logger.LogWarning(
                    "{Permission} permission was denied; the operator can be asked again, but {Consequence} until then.",
                    result.Kind,
                    consequence);
                return;

            case PermissionOutcome.PermanentlyDenied:
                logger.LogWarning(
                    "{Permission} permission is permanently denied; the operator must grant it in the application settings, because {Consequence} until then.",
                    result.Kind,
                    consequence);
                return;

            default:
                logger.LogInformation(
                    "{Permission} permission is unavailable on this platform, so {Consequence} is not expected to work here.",
                    result.Kind,
                    consequence);
                return;
        }
    }
}
