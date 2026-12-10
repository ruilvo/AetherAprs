// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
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
 /// The burst waits for <see cref="IPermissionPromptGate"/> before asking anything. The
 /// platform answers a prompt through its foreground window, and startup begins before
 /// that window exists, so asking earlier reports every kind as unavailable and shows
 /// nothing. A kind that comes back unavailable without a dialog having been shown is
 /// asked again on the next opening of the gate, which keeps a re-created window from
 /// silently dropping the permissions the operator never answered.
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
    /// How long the burst waits for a window that can host a dialog.
    /// </summary>
    /// <remarks>
    /// Long enough for a cold start to finish creating its activity, short enough that a
    /// host which will never show a dialog does not hold the steps after the burst — the
    /// session and the ports — behind it.
    /// </remarks>
    internal static readonly TimeSpan WindowWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Remembers the kinds no window could ask about, so the next launch and the
    /// operator-facing banner agree on what is still owed.
    /// </summary>
    private static readonly ConcurrentDictionary<PermissionKind, bool> _unasked = new();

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
    /// Gets the kinds the launch burst has not managed to ask yet.
    /// </summary>
    public static IReadOnlyList<PermissionKind> Unasked =>
        [.. AllRequestedKinds.Where(kind => _unasked.ContainsKey(kind))];

    /// <summary>
    /// Requests every permission the application can use.
    /// </summary>
    /// <param name="permissions">The platform permission adapter.</param>
    /// <param name="gate">Decides when an operator can be shown a dialog.</param>
    /// <param name="logger">The logger for denied permissions.</param>
    /// <param name="cancellationToken">Cancels between prompts.</param>
    /// <param name="attention">
    /// Collects the outcomes that still need the operator, so a page can show them
    /// and offer the settings shortcut.
    /// </param>
    public static async Task RequestAsync(
        IPermissionService permissions,
        IPermissionPromptGate gate,
        ILogger logger,
        CancellationToken cancellationToken,
        IPermissionAttentionReporter? attention = null)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(logger);

        // The gate is waited on once, before the loop: an operator who can be shown a
        // dialog keeps that ability for every kind of this burst, and waiting again per
        // kind would only make one window's worth of work look like several.
        //
        // The wait is bounded, because startup may not depend on a window that never
        // comes. A host that cannot open the gate leaves the burst recording every kind
        // as still owed instead of hanging the steps behind it.
        using CancellationTokenSource waitBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitBudget.CancelAfter(WindowWait);

        try
        {
            await gate.WaitAsync(waitBudget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            foreach (PermissionKind kind in AllRequestedKinds)
            {
                _unasked[kind] = true;
            }

            logger.LogWarning(
                "No window could show a permission dialog within {Budget}, so the whole burst is still owed.",
                WindowWait);
            return;
        }

        int asked = 0;
        foreach (PermissionKind kind in AllRequestedKinds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            PermissionRequestResult result = await permissions
                .RequestAsync(kind, cancellationToken)
                .ConfigureAwait(false);

            if (result.Outcome == PermissionOutcome.Unavailable)
            {
                // Unavailable means the platform could not ask, not that the operator
                // refused. Reporting it would clear the banner for a permission nobody was
                // asked about, so the kind is remembered as still owed instead.
                _unasked[kind] = true;
                logger.LogDebug(
                    "{Permission} permission could not be asked yet; it stays on the list for the next window.",
                    kind);
                continue;
            }

            asked++;
            _ = _unasked.TryRemove(kind, out _);
            attention?.Report(result);
            LogOutcome(logger, result, Consequence(kind));
        }

        // The run finishes either way: startup must not hold a port or a session open
        // while it waits for a window the platform may never provide. What was not asked
        // is recorded so the next launch, and the banner, still know about it.
        if (asked == 0)
        {
            logger.LogWarning(
                "No permission could be asked, so nothing was granted or denied; the whole burst is still owed.");
        }
        else
        {
            // Information, not Debug: this is the one line that proves the burst reached a
            // window that could host a dialog, and a released package must write it.
            logger.LogInformation(
                "Asked for {Asked} of {Total} permissions.",
                asked,
                AllRequestedKinds.Count);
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
