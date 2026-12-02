// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Localization;
using AetherAprs.Services.Platform;

namespace AetherAprs.Android.Services.Transports;

/// <summary>
/// Asks the one permission service for Bluetooth access and translates its result
/// into the exception a connector reports.
/// </summary>
/// <remarks>
/// The connector used to own a second classifier and never reported its outcome, so
/// a permanent denial found while connecting was not remembered. This helper is the
/// one boundary between the permission vocabulary and the connector's failures: it
/// reports every outcome and throws only after the service has classified it.
/// </remarks>
internal static class BluetoothPermissionPrompt
{
    /// <summary>
    /// Ensures the Bluetooth permission is granted, throwing the connector's
    /// failure when it is not.
    /// </summary>
    /// <param name="permissions">The application's permission gateway.</param>
    /// <param name="attention">Records outcomes that still need the operator.</param>
    /// <param name="cancellationToken">Cancels the prompt.</param>
    /// <exception cref="UnauthorizedAccessException">The operator denied the permission.</exception>
    /// <exception cref="TimeoutException">The prompt was not answered.</exception>
    public static async Task EnsureAsync(
        IPermissionService permissions,
        IPermissionAttentionReporter attention,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(attention);

        PermissionRequestResult result = await permissions
            .RequestAsync(PermissionKind.Bluetooth, cancellationToken)
            .ConfigureAwait(false);

        // Report before translating: the attention list must learn about a denial
        // even though the connector is about to throw the result away.
        attention.Report(result);

        switch (result.Outcome)
        {
            case PermissionOutcome.Granted:
                return;
            case PermissionOutcome.Denied:
            case PermissionOutcome.PermanentlyDenied:
                throw new UnauthorizedAccessException(Strings.Get("PermissionBluetoothDenied"));
            case PermissionOutcome.Unavailable:
                throw new TimeoutException(Strings.Get("PermissionBluetoothUnavailable"));
            default:
                throw new InvalidOperationException(
                    $"The Bluetooth permission outcome {result.Outcome} is unknown.");
        }
    }
}
