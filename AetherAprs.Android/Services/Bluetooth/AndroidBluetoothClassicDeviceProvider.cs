// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Android.Services.Transports;
using AetherAprs.Services.Bluetooth;
using AetherAprs.Services.Platform;

using Android.Bluetooth;

namespace AetherAprs.Android.Services.Bluetooth;

/// <summary>
/// Returns bonded Bluetooth Classic devices for SPP device picker UI.
/// </summary>
public sealed class AndroidBluetoothClassicDeviceProvider(
    IPermissionService permissions,
    IPermissionAttentionReporter permissionAttention) : IBluetoothClassicDeviceProvider
{
    private readonly IPermissionService _permissions =
        permissions ?? throw new ArgumentNullException(nameof(permissions));
    private readonly IPermissionAttentionReporter _permissionAttention =
        permissionAttention ?? throw new ArgumentNullException(nameof(permissionAttention));

    public bool IsSupported => true;

    public Task EnsurePermissionAsync(CancellationToken cancellationToken = default) =>
        BluetoothPermissionPrompt.EnsureAsync(_permissions, _permissionAttention, cancellationToken);

    public async Task<IReadOnlyList<BluetoothClassicDevice>> GetBondedDevicesAsync(
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(cancellationToken).ConfigureAwait(false);

        BluetoothAdapter adapter = BluetoothPermissionHelper.GetAdapterOrThrow();
        ICollection<BluetoothDevice>? bonded = adapter.BondedDevices;
        if (bonded is null || bonded.Count == 0)
        {
            return [];
        }

        return [.. bonded
            .Where(device => device is not null && !string.IsNullOrWhiteSpace(device.Address))
            .Select(device => new BluetoothClassicDevice(device!.Address!, device.Name))
            .OrderBy(device => device.Name ?? device.Address, StringComparer.OrdinalIgnoreCase)];
    }
}
