// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Android.Services.Bluetooth;
using AetherAprs.Configuration;
using AetherAprs.Services.Platform;
using AetherAprs.Transports.Kiss;

using Android.Bluetooth;

namespace AetherAprs.Android.Services.Transports;

/// <summary>
/// Connects a KISS byte stream over Bluetooth LE GATT (Nordic UART by default).
/// </summary>
public sealed class BluetoothLeKissStreamConnector(
    IPermissionService permissions,
    IPermissionAttentionReporter permissionAttention) : IKissStreamConnector
{

    /// <inheritdoc />
    public KissTransportKind Transport => KissTransportKind.BluetoothLe;

    public Type SettingsType => typeof(BluetoothLeKissTransportSettings);

    public bool IsSupported => true;

    /// <inheritdoc />
    public Task<Stream> ConnectAsync(IKissTransportSettings settings, CancellationToken cancellationToken = default) =>
        ConnectAsync(settings, KissConnectionContext.None, cancellationToken);

    public async Task<Stream> ConnectAsync(
        IKissTransportSettings settings,
        KissConnectionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings is not BluetoothLeKissTransportSettings leSettings)
        {
            string reason = $"Expected {nameof(BluetoothLeKissTransportSettings)}, got {settings.GetType().Name}.";
            context.Report(KissConnectionProgress.Failed(
                Transport,
                KissConnectionStage.PreparingTransport,
                reason));

            throw new ArgumentException(reason, nameof(settings));
        }

        // Address validation and device resolution are the same for every Bluetooth
        // transport, so the shared preamble runs them and reports the stage that fails.
        // Permission is requested once at launch (ADR-0037), so connect proceeds
        // without prompting; a denied permission surfaces as a user-facing failure.
        BluetoothKissPrepared<BluetoothAdapter, BluetoothDevice> prepared =
            await BluetoothKissPreamble.PrepareAsync(
                new BluetoothKissTarget(
                    Transport,
                    "Bluetooth LE",
                    leSettings.DeviceAddress,
                    nameof(settings)),
                context,
                BluetoothAdapterProvider.GetAdapterOrThrow,
                static adapter => adapter.IsEnabled,
                static (adapter, address) => adapter.GetRemoteDevice(address),
                cancellationToken).ConfigureAwait(false);

        context.Report(Transport, KissConnectionStage.ConnectingTransport);

        try
        {
            return await BluetoothLeGattDuplexStream.ConnectAsync(
                prepared.Device,
                leSettings.ServiceUuid,
                leSettings.RxCharacteristicUuid,
                leSettings.TxCharacteristicUuid,
                context,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (KissConnectionException)
        {
            // The stream reported the precise GATT stage it stopped at and carries it
            // on the exception, so the session records that stage rather than a
            // generic connect failure.
            throw;
        }
        catch (Exception ex)
        {
            // A stack exception before the first GATT callback never reached the
            // stream, so the connector reports it at the stage it knows about.
            context.Report(KissConnectionProgress.Failed(
                Transport,
                KissConnectionStage.ConnectingTransport,
                ex.Message));
            throw;
        }
    }
}
