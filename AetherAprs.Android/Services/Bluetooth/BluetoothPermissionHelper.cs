// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Platform;

using Android;
using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;

using AndroidX.Core.Content;

namespace AetherAprs.Android.Services.Bluetooth;

/// <summary>
/// Shared runtime permission helper for Bluetooth Scan/Connect on API 31+.
/// </summary>
/// <remarks>
/// The request itself goes through the activity's permission queue — the same path
/// every other permission uses — so concurrent port starts cannot lose a prompt,
/// an unanswered dialog is bounded by that queue's timeout, and "abandoned" stays
/// distinct from "denied". This helper only decides whether a request is needed and
/// translates the outcome into the exception a connector reports.
/// </remarks>
internal static class BluetoothPermissionHelper
{
    /// <summary>The permissions every Bluetooth operation needs on API 31+.</summary>
    private static readonly string[] RequiredPermissions =
    [
        Manifest.Permission.BluetoothScan,
        Manifest.Permission.BluetoothConnect
    ];

    /// <summary>Whether both Bluetooth permissions are currently granted.</summary>
    public static bool HasBluetoothPermissions()
    {
        Context context = global::Android.App.Application.Context;
        return RequiredPermissions.All(permission =>
            ContextCompat.CheckSelfPermission(context, permission) == Permission.Granted);
    }

    /// <summary>
    /// Ensures both Bluetooth permissions are granted, prompting through the
    /// activity's permission queue when they are not.
    /// </summary>
    /// <remarks>
    /// An unanswered prompt is asked once more before it fails: the first request
    /// is often shown while the queue is still busy with another permission, and
    /// its deadline can expire before the dialog ever reaches the screen. Only a
    /// read of the live grant decides success, so a granted permission whose
    /// prompt was reported as unanswered still proceeds.
    /// </remarks>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was cancelled while the prompt was open.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">The operator did not grant permission.</exception>
    /// <exception cref="TimeoutException">No answer arrived for the prompt.</exception>
    public static async Task EnsurePermissionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (HasBluetoothPermissions())
        {
            return;
        }

        MainActivity activity = MainActivity.Instance
            ?? throw new InvalidOperationException("MainActivity is not available to request Bluetooth permissions.");

        // The activity owns the request id and settles exactly one prompt with it, so
        // a second request while a dialog is open queues behind this one instead of
        // being dropped by the platform.
        PermissionPromptResult prompt = await activity
            .RequestBluetoothPermissionAsync()
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        BluetoothPermissionAction action = BluetoothPermissionDecision.Classify(
            prompt,
            HasBluetoothPermissions());

        if (action == BluetoothPermissionAction.PromptNotAnswered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            prompt = await activity
                .RequestBluetoothPermissionAsync()
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            action = BluetoothPermissionDecision.Classify(prompt, HasBluetoothPermissions());
        }

        switch (action)
        {
            case BluetoothPermissionAction.Proceed:
                return;
            case BluetoothPermissionAction.PromptNotAnswered:
                throw new TimeoutException("The Bluetooth permission prompt was not answered.");
            default:
                throw new UnauthorizedAccessException("Bluetooth permissions were not granted.");
        }
    }

    public static BluetoothAdapter GetAdapterOrThrow()
    {
        Context context = global::Android.App.Application.Context;
        if (context.GetSystemService(Context.BluetoothService) is BluetoothManager manager
            && manager.Adapter is BluetoothAdapter adapter)
        {
            return adapter;
        }

        throw new InvalidOperationException("Bluetooth adapter is not available on this device.");
    }
}
