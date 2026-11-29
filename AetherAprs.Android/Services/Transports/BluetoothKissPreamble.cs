// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Transports.Kiss;

namespace AetherAprs.Android.Services.Transports;

/// <summary>
/// What a Bluetooth KISS connector is trying to reach, described without any
/// Android type so the shared connect preamble can be unit-tested.
/// </summary>
/// <param name="Transport">Transport family the connector serves.</param>
/// <param name="DeviceLabel">Operator-facing name of the transport ("Bluetooth LE").</param>
/// <param name="ConfiguredAddress">Address exactly as the operator stored it.</param>
/// <param name="AddressParameterName">Parameter name used when the address is rejected.</param>
internal readonly record struct BluetoothKissTarget(
    KissTransportKind Transport,
    string DeviceLabel,
    string? ConfiguredAddress,
    string AddressParameterName);

/// <summary>
/// The adapter and device a connect preamble resolved.
/// </summary>
/// <param name="Adapter">Adapter that answered, still needed by the caller.</param>
/// <param name="Device">Device to connect to.</param>
/// <typeparam name="TAdapter">Platform adapter type.</typeparam>
/// <typeparam name="TDevice">Platform device type.</typeparam>
internal readonly record struct BluetoothKissPrepared<TAdapter, TDevice>(TAdapter Adapter, TDevice Device)
    where TAdapter : class
    where TDevice : class;

/// <summary>
/// Walks the stages every Bluetooth KISS connect shares — settings, address,
/// permission, adapter and device — reporting each one before it runs.
/// </summary>
/// <remarks>
/// Both Bluetooth connectors used to carry their own copy of this sequence, and the
/// copies had already drifted. Keeping one copy means a new stage, a different
/// message or a stricter validation only has to be changed once, and the platform
/// calls arrive as delegates so every branch can be exercised without a device.
/// </remarks>
internal static class BluetoothKissPreamble
{
    /// <summary>
    /// Resolves the device to connect to, reporting the stage that failed.
    /// </summary>
    /// <typeparam name="TAdapter">Platform adapter type.</typeparam>
    /// <typeparam name="TDevice">Platform device type.</typeparam>
    /// <param name="target">What the connector is trying to reach.</param>
    /// <param name="context">Per-attempt progress context from the session.</param>
    /// <param name="ensurePermissionAsync">Requests the runtime permission the transport needs.</param>
    /// <param name="getAdapter">Returns the Bluetooth adapter, throwing when it is unavailable.</param>
    /// <param name="isAdapterEnabled">Whether the adapter is switched on.</param>
    /// <param name="getRemoteDevice">Resolves a normalized address, or null when unknown.</param>
    /// <param name="cancellationToken">Cancels the permission prompt.</param>
    /// <returns>The resolved adapter and device.</returns>
    /// <exception cref="ArgumentException">The configured address is missing or malformed.</exception>
    /// <exception cref="OperationCanceledException">The permission prompt was cancelled.</exception>
    /// <exception cref="InvalidOperationException">
    /// The transport is unavailable, the adapter is disabled or the device is unknown.
    /// </exception>
    public static async Task<BluetoothKissPrepared<TAdapter, TDevice>> PrepareAsync<TAdapter, TDevice>(
        BluetoothKissTarget target,
        KissConnectionContext context,
        Func<CancellationToken, Task> ensurePermissionAsync,
        Func<TAdapter> getAdapter,
        Func<TAdapter, bool> isAdapterEnabled,
        Func<TAdapter, string, TDevice?> getRemoteDevice,
        CancellationToken cancellationToken)
        where TAdapter : class
        where TDevice : class
    {
        ArgumentNullException.ThrowIfNull(ensurePermissionAsync);
        ArgumentNullException.ThrowIfNull(getAdapter);
        ArgumentNullException.ThrowIfNull(isAdapterEnabled);
        ArgumentNullException.ThrowIfNull(getRemoteDevice);

        context.Report(target.Transport, KissConnectionStage.PreparingTransport);

        if (string.IsNullOrWhiteSpace(target.ConfiguredAddress))
        {
            string required = $"{target.DeviceLabel} device address is required.";
            context.Report(KissConnectionProgress.Failed(
                target.Transport,
                KissConnectionStage.PreparingTransport,
                required));

            throw new ArgumentException(required, target.AddressParameterName);
        }

        // The stack throws on a malformed address instead of returning null, so the
        // format is rejected before a prompt is shown or the adapter is touched.
        string address = BluetoothDeviceAddress.Normalize(
            target.ConfiguredAddress,
            target.AddressParameterName);

        context.Report(target.Transport, KissConnectionStage.RequestingPermission);

        try
        {
            await ensurePermissionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            context.Report(KissConnectionProgress.Cancelled(
                target.Transport,
                KissConnectionStage.RequestingPermission));
            throw;
        }
        catch (Exception ex)
        {
            context.Report(KissConnectionProgress.Failed(
                target.Transport,
                KissConnectionStage.RequestingPermission,
                ex.Message));
            throw;
        }

        context.Report(target.Transport, KissConnectionStage.ResolvingDevice);

        try
        {
            TAdapter adapter = getAdapter();
            if (!isAdapterEnabled(adapter))
            {
                throw new InvalidOperationException("Bluetooth is disabled.");
            }

            TDevice device = getRemoteDevice(adapter, address)
                ?? throw new InvalidOperationException(
                    $"{target.DeviceLabel} device '{address}' was not found.");

            return new BluetoothKissPrepared<TAdapter, TDevice>(adapter, device);
        }
        catch (Exception ex)
        {
            context.Report(KissConnectionProgress.Failed(
                target.Transport,
                KissConnectionStage.ResolvingDevice,
                ex.Message));
            throw;
        }
    }
}
