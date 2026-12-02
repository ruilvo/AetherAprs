// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using Android.Bluetooth;
using Android.Content;

namespace AetherAprs.Android.Services.Bluetooth;

/// <summary>
/// Resolves the process-wide Bluetooth adapter once, for every Bluetooth path.
/// </summary>
internal static class BluetoothAdapterProvider
{
    /// <summary>
    /// Gets the Bluetooth adapter or throws when the device has none.
    /// </summary>
    /// <returns>The system Bluetooth adapter.</returns>
    /// <exception cref="InvalidOperationException">
    /// The device has no Bluetooth manager or adapter.
    /// </exception>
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
