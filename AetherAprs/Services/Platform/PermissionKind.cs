// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Services.Platform;

/// <summary>
/// A runtime permission the application may have to request.
/// </summary>
public enum PermissionKind
{
    /// <summary>Permission to post notifications, required before a foreground service may run.</summary>
    Notifications,

    /// <summary>Permission to scan for and connect to Bluetooth devices.</summary>
    Bluetooth,

    /// <summary>Permission to read the device location.</summary>
    Location,

    /// <summary>
    /// Permission to keep receiving location updates while the application is not in
    /// the foreground. On Android 11 and later only the application settings can grant
    /// it, so a refusal is a settings problem rather than something to re-ask.
    /// </summary>
    BackgroundLocation,

    /// <summary>Permission to record audio for AFSK decoding and transmission.</summary>
    Audio,

    /// <summary>
    /// Exemption from battery optimization, so location tracking is not deferred
    /// while the application is in the background.
    /// </summary>
    BatteryOptimization
}

/// <summary>
/// The platform request behind each <see cref="PermissionKind"/>.
/// </summary>
/// <remarks>
/// <para>
/// The Android permission names are the platform contract, so they are literals in
/// this one place instead of a reference to <c>Android.Manifest</c>: the core
/// library does not depend on the Android SDK, but both the platform head and the
/// tests need the same answer. Every consumer asks this table instead of carrying
/// its own copy of the names.
/// </para>
/// <para>
/// <see cref="PermissionKind.BatteryOptimization"/> deliberately has no runtime
/// permission; the platform routes it to the settings intent. Its empty array is
/// the honest answer to "which permissions do I ask for?", not a missing entry.
/// </para>
/// </remarks>
internal static class PermissionKindMapping
{
    /// <summary>
    /// Gets the Android permissions to request for <paramref name="kind"/>, and the
    /// rule that decides when their answer satisfies the request.
    /// </summary>
    /// <param name="kind">The permission the application wants.</param>
    /// <returns>The permission names and the satisfaction rule.</returns>
    internal static (string[] Permissions, PermissionSatisfaction Satisfaction) GetRequestShape(
        PermissionKind kind) => kind switch
        {
            PermissionKind.Notifications =>
                (["android.permission.POST_NOTIFICATIONS"], PermissionSatisfaction.All),
            PermissionKind.Bluetooth =>
                (
                    [
                        "android.permission.BLUETOOTH_SCAN",
                        "android.permission.BLUETOOTH_CONNECT",
                    ],
                    PermissionSatisfaction.All
                ),
            PermissionKind.Audio =>
                (["android.permission.RECORD_AUDIO"], PermissionSatisfaction.All),
            PermissionKind.Location =>
                (
                    [
                        "android.permission.ACCESS_FINE_LOCATION",
                        "android.permission.ACCESS_COARSE_LOCATION",
                    ],
                    PermissionSatisfaction.Any
                ),
            PermissionKind.BackgroundLocation =>
                (["android.permission.ACCESS_BACKGROUND_LOCATION"], PermissionSatisfaction.All),
            PermissionKind.BatteryOptimization =>
                ([], PermissionSatisfaction.All),
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "The permission has no request shape."),
        };

    /// <summary>
    /// Applies the request's satisfaction rule to the platform's grant results.
    /// </summary>
    /// <param name="satisfaction">The rule the request was made with.</param>
    /// <param name="grants">One result per requested permission, in request order.</param>
    /// <returns>Whether the request is satisfied.</returns>
    internal static bool IsSatisfied(
        PermissionSatisfaction satisfaction,
        ReadOnlySpan<bool> grants) => satisfaction switch
        {
            PermissionSatisfaction.All => IsEveryGranted(grants),
            PermissionSatisfaction.Any => IsAnyGranted(grants),
            _ => throw new ArgumentOutOfRangeException(
                nameof(satisfaction),
                satisfaction,
                "The satisfaction rule is unknown."),
        };

    private static bool IsEveryGranted(ReadOnlySpan<bool> grants)
    {
        // An empty request is not satisfied: a permission kind that asks for nothing
        // is a settings intent, and treating zero answers as success would report a
        // grant that the platform never made.
        if (grants.IsEmpty)
        {
            return false;
        }

        foreach (bool granted in grants)
        {
            if (!granted)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAnyGranted(ReadOnlySpan<bool> grants)
    {
        foreach (bool granted in grants)
        {
            if (granted)
            {
                return true;
            }
        }

        return false;
    }
}
