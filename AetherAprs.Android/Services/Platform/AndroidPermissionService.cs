// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Platform;

using Android.Content;

using AndroidX.Core.Content;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Android.Services.Platform;

/// <summary>
/// Android implementation of permission service.
/// </summary>
public class AndroidPermissionService(ILogger<AndroidPermissionService> logger) : IPermissionService, IPermissionGrantRechecker
{
    // Android reports "should show rationale" as false both before the first
    // request and after a permanent denial, so the service remembers which kinds
    // it already asked about. Only a kind that was asked before and no longer
    // suggests a rationale is a permanent denial.
    private static readonly ConcurrentDictionary<PermissionKind, bool> _promptedKinds = new();

    private readonly ILogger<AndroidPermissionService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    // Recheck outcomes are compared across resume cycles, so the record has to
    // outlive a single read.
    private readonly PermissionGrantTracker _grantTracker = new();

    /// <inheritdoc/>
    public async Task<PermissionRequestResult> RequestAsync(
        PermissionKind kind,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        MainActivity? activity = MainActivity.Instance;
        if (activity == null || activity.IsDestroyed)
        {
            return PermissionRequestResult.Unavailable(kind);
        }

        if (!IsRequiredOnThisPlatform(kind))
        {
            return PermissionRequestResult.Granted(kind);
        }

        if (kind == PermissionKind.BatteryOptimization)
        {
            return RequestBatteryOptimizationExemption(activity);
        }

        bool requestedBefore = _promptedKinds.ContainsKey(kind);
        PermissionPromptResult prompt = await PromptAsync(activity, kind).ConfigureAwait(false);
        if (prompt == PermissionPromptResult.Abandoned)
        {
            // No dialog answered: a teardown, an activity that is gone, or the
            // operator walking away. Recording a denial would be wrong.
            return PermissionRequestResult.Unavailable(kind);
        }

        bool granted = prompt == PermissionPromptResult.Granted;

        // The permission was asked about either way; a later read without a
        // rationale and without a grant is then a permanent denial, not a first
        // denial the operator can be asked about again.
        _promptedKinds[kind] = true;

        return PermissionRequestPolicy.Evaluate(
            kind,
            granted,
            HasRationale(activity, kind),
            requestedBefore);
    }

    /// <inheritdoc/>
    public Task<bool> OpenApplicationSettingsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        MainActivity? activity = MainActivity.Instance;
        if (activity == null || activity.IsDestroyed)
        {
            return Task.FromResult(false);
        }

        try
        {
            Intent intent = new(global::Android.Provider.Settings.ActionApplicationDetailsSettings);
            intent.SetData(global::Android.Net.Uri.Parse($"package:{activity.PackageName}"));
            intent.AddFlags(global::Android.Content.ActivityFlags.NewTask);
            activity.StartActivity(intent);
            return Task.FromResult(true);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not open application settings");
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// Reads the current grant for a permission without prompting the operator,
    /// so a resumed activity can notice a grant revoked or restored in the system
    /// settings and a background service can decide whether it may keep working.
    /// </summary>
    /// <param name="kind">The permission to read.</param>
    /// <returns>The grant state, or <see cref="PermissionGrant.Unsupported"/>.</returns>
    public PermissionGrant Read(PermissionKind kind)
    {
        // A background service has no activity to ask, but the application context
        // can still answer every grant. Only prompting needs the activity.
        Context context = global::Android.App.Application.Context;
        if (context is null)
        {
            // No host means no honest answer; guessing "denied" would record an
            // operator choice that never happened.
            return PermissionGrant.Unsupported;
        }

        try
        {
            if (!IsRequiredOnThisPlatform(kind))
            {
                return PermissionGrant.Granted;
            }

            if (kind == PermissionKind.BatteryOptimization)
            {
                if (context.GetSystemService(global::Android.Content.Context.PowerService) is not global::Android.OS.PowerManager powerManager)
                {
                    return PermissionGrant.Unsupported;
                }

                return powerManager.IsIgnoringBatteryOptimizations(context.PackageName!)
                    ? PermissionGrant.Granted
                    : PermissionGrant.Denied;
            }

            (string[] permissions, PermissionSatisfaction satisfaction) =
                PermissionKindMapping.GetRequestShape(kind);
            bool[] grants = new bool[permissions.Length];
            for (int index = 0; index < permissions.Length; index++)
            {
                grants[index] = IsGranted(context, permissions[index]);
            }

            bool granted = PermissionKindMapping.IsSatisfied(satisfaction, grants);

            return granted ? PermissionGrant.Granted : PermissionGrant.Denied;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read the current {Permission} grant", kind);
            return PermissionGrant.Unsupported;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<PermissionGrantTransition> Recheck()
    {
        MainActivity? activity = MainActivity.Instance;
        if (activity == null || activity.IsDestroyed)
        {
            return [];
        }

        List<PermissionGrantTransition> transitions = [];
        foreach (PermissionKind kind in Enum.GetValues<PermissionKind>())
        {
            transitions.Add(_grantTracker.Observe(
                kind,
                Read(kind),
                HasRationale(activity, kind),
                _promptedKinds.ContainsKey(kind)));
        }

        return transitions;
    }

    private static bool IsGranted(Context context, string permission) =>
        ContextCompat.CheckSelfPermission(context, permission) == global::Android.Content.PM.Permission.Granted;

    private static bool IsRequiredOnThisPlatform(PermissionKind kind) => kind switch
    {
        // Both permissions only exist as runtime permissions from these levels; the
        // older levels declare them in the manifest, so nothing has to be prompt.
        PermissionKind.Notifications => global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.Tiramisu,
        PermissionKind.Bluetooth => global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.S,
        PermissionKind.Location => true,
        PermissionKind.BackgroundLocation => true,
        PermissionKind.Audio => true,
        PermissionKind.BatteryOptimization => true,
        _ => throw new ArgumentOutOfRangeException(
            nameof(kind),
            kind,
            "The permission has no platform requirement."),
    };

    private static Task<PermissionPromptResult> PromptAsync(
        MainActivity activity,
        PermissionKind kind) => kind switch
        {
            PermissionKind.Notifications => activity.RequestNotificationPermissionAsync(),
            PermissionKind.Bluetooth => activity.RequestBluetoothAccessAsync(),
            PermissionKind.Location => RequestLocationAsync(activity),
            PermissionKind.BackgroundLocation => RequestBackgroundLocationAsync(activity),
            PermissionKind.Audio => activity.RequestAudioPermissionAsync(),
            PermissionKind.BatteryOptimization => Task.FromResult(PermissionPromptResult.Abandoned),
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "The permission has no prompt."),
        };

    private static async Task<PermissionPromptResult> RequestBackgroundLocationAsync(MainActivity activity)
    {
        // Background location is queued like every other prompt. On Android 11 and
        // later the system may route the answer through the app settings page, but
        // the activity still reports it through the same result callback.
        bool granted = await activity.RequestBackgroundLocationPermissionAsync().ConfigureAwait(false);
        return granted ? PermissionPromptResult.Granted : PermissionPromptResult.Denied;
    }

    private static async Task<PermissionPromptResult> RequestLocationAsync(MainActivity activity)
    {
        // Location joins the one prompt queue; its fine-or-coarse pair and the
        // "either is enough" rule come from PermissionKindMapping.
        bool granted = await activity.RequestLocationPermissionsAsync().ConfigureAwait(false);
        return granted ? PermissionPromptResult.Granted : PermissionPromptResult.Denied;
    }

    private static bool HasRationale(MainActivity activity, PermissionKind kind)
    {
        string[] permissions = PermissionKindMapping.GetRequestShape(kind).Permissions;
        foreach (string permission in permissions)
        {
            if (activity.ShouldShowRequestPermissionRationale(permission))
            {
                return true;
            }
        }

        return false;
    }

    private PermissionRequestResult RequestBatteryOptimizationExemption(MainActivity activity)
    {
        if (activity.GetSystemService(global::Android.Content.Context.PowerService) is not global::Android.OS.PowerManager powerManager)
        {
            return PermissionRequestResult.Unavailable(PermissionKind.BatteryOptimization);
        }

        if (powerManager.IsIgnoringBatteryOptimizations(activity.PackageName!))
        {
            return PermissionRequestResult.Granted(PermissionKind.BatteryOptimization);
        }

        try
        {
            // The system dialog result is asynchronous and outside our control, so a
            // plain denial reports "prompt shown" and the caller may ask again.
            Intent intent = new(global::Android.Provider.Settings.ActionRequestIgnoreBatteryOptimizations);
            intent.SetData(global::Android.Net.Uri.Parse($"package:{activity.PackageName}"));
            intent.AddFlags(global::Android.Content.ActivityFlags.NewTask);
            activity.StartActivity(intent);
            return PermissionRequestResult.Denied(PermissionKind.BatteryOptimization);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not open battery optimization settings");
            return PermissionRequestResult.Unavailable(PermissionKind.BatteryOptimization);
        }
    }
}
