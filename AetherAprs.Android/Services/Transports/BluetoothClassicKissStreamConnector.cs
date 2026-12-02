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

using Java.Util;

namespace AetherAprs.Android.Services.Transports;

/// <summary>
/// Connects a KISS byte stream over Bluetooth Classic SPP (RFCOMM).
/// </summary>
public sealed class BluetoothClassicKissStreamConnector(
    IPermissionService permissions,
    IPermissionAttentionReporter permissionAttention) : IKissStreamConnector
{
    private static readonly UUID SppUuid = UUID.FromString("00001101-0000-1000-8000-00805F9B34FB")!;

    private readonly IPermissionService _permissions =
        permissions ?? throw new ArgumentNullException(nameof(permissions));
    private readonly IPermissionAttentionReporter _permissionAttention =
        permissionAttention ?? throw new ArgumentNullException(nameof(permissionAttention));

    /// <summary>
    /// Upper bound for one blocking RFCOMM connect attempt. Some stacks report a
    /// connection failure only after 10–30 seconds, and a hung peer can block
    /// indefinitely; the socket is closed when this bound expires and the attempt
    /// is retried once with a fresh socket, so a slow but working link is not
    /// turned into a failure. Two attempts bound the whole connect at one minute.
    /// </summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public KissTransportKind Transport => KissTransportKind.BluetoothClassicSpp;

    public Type SettingsType => typeof(BluetoothClassicKissTransportSettings);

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

        if (settings is not BluetoothClassicKissTransportSettings classicSettings)
        {
            string reason = $"Expected {nameof(BluetoothClassicKissTransportSettings)}, got {settings.GetType().Name}.";
            context.Report(KissConnectionProgress.Failed(
                Transport,
                KissConnectionStage.PreparingTransport,
                reason));

            throw new ArgumentException(reason, nameof(settings));
        }

        // Address validation, the permission prompt and device resolution are the
        // same for every Bluetooth transport, so the shared preamble runs them and
        // reports the stage that fails.
        BluetoothKissPrepared<BluetoothAdapter, BluetoothDevice> prepared =
            await BluetoothKissPreamble.PrepareAsync(
                new BluetoothKissTarget(
                    Transport,
                    "Bluetooth Classic",
                    classicSettings.DeviceAddress,
                    nameof(settings)),
                context,
                (cancellationToken) => BluetoothPermissionPrompt.EnsureAsync(
                    _permissions,
                    _permissionAttention,
                    cancellationToken),
                BluetoothPermissionHelper.GetAdapterOrThrow,
                static adapter => adapter.IsEnabled,
                static (adapter, address) => adapter.GetRemoteDevice(address),
                cancellationToken).ConfigureAwait(false);

        BluetoothAdapter adapter = prepared.Adapter;
        BluetoothDevice device = prepared.Device;

        try
        {
            // Cancel discovery to improve connection reliability.
            if (adapter.IsDiscovering)
            {
                adapter.CancelDiscovery();
            }

            cancellationToken.ThrowIfCancellationRequested();

            context.Report(KissConnectionProgress.Progress(
                Transport,
                KissConnectionStage.ConnectingTransport) with
            {
                SppLinkState = KissSppLinkState.Connecting
            });

            // One attempt per socket: a timed-out blocking connect leaves the
            // handle unusable, so the retry builds a fresh one.
            BluetoothSocket connected = await BlockingConnectRetry.RunAsync(
                attemptToken => ConnectOnceAsync(device, classicSettings.DeviceAddress, attemptToken),
                BlockingConnectRetry.DefaultAttempts,
                cancellationToken).ConfigureAwait(false);

            context.Report(KissConnectionProgress.Ready(
                Transport,
                sppLinkState: KissSppLinkState.Connected));

            return new BluetoothSocketDuplexStream(connected);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The wait was bounded or cancelled while Connect() may still be
            // blocked; the attempt closes its own socket on every failure path.
            context.Report(KissConnectionProgress.Cancelled(
                Transport,
                KissConnectionStage.ConnectingTransport,
                KissSppLinkState.Connecting));
            throw;
        }
        catch (Exception ex)
        {
            context.Report(KissConnectionProgress.Failed(
                Transport,
                KissConnectionStage.ConnectingTransport,
                ex.Message) with
            {
                SppLinkState = KissSppLinkState.Connecting
            });
            throw;
        }
    }

    /// <summary>
    /// Opens one RFCOMM socket and connects it within
    /// <see cref="ConnectTimeout"/>, returning the socket only once the link is up.
    /// </summary>
    private static async Task<BluetoothSocket> ConnectOnceAsync(
        BluetoothDevice device,
        string address,
        CancellationToken cancellationToken)
    {
        BluetoothSocket socket = device.CreateRfcommSocketToServiceRecord(SppUuid)
            ?? throw new InvalidOperationException("Failed to create RFCOMM socket for SPP.");

        try
        {
            using (cancellationToken.Register(() => CloseSocket(socket)))
            {
                await BlockingConnectTimeout
                    .RunAsync(socket.Connect, ConnectTimeout, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!socket.IsConnected)
            {
                throw new IOException($"Failed to connect to Bluetooth Classic device '{address}'.");
            }

            return socket;
        }
        catch
        {
            // Releasing the socket also unblocks a native call still running past
            // the bound; leaving it open would leak the attempt on the stack.
            CloseAndDispose(socket);
            throw;
        }
    }

    private static void CloseAndDispose(BluetoothSocket? socket)
    {
        if (socket is null)
        {
            return;
        }

        CloseSocket(socket);

        try
        {
            socket.Dispose();
        }
        catch
        {
            // Ignore dispose failures while propagating the connect failure.
        }
    }

    private static void CloseSocket(global::Android.Bluetooth.BluetoothSocket socket)
    {
        try
        {
            socket.Close();
        }
        catch
        {
            // Best-effort cancel/cleanup.
        }
    }
}
