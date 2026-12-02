// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Localization;

namespace AetherAprs.Configuration;

/// <summary>
/// The one place a port or transport settings type is turned into the name an
/// operator reads.
/// </summary>
/// <remarks>
/// Four surfaces name a type — the port card, the port type picker, the transport
/// picker and the "transport unavailable" warning. Each used to carry its own switch,
/// so a new transport could ship named on one surface and fall through to a raw type
/// name on another. Keeping the mapping here means a type is either named everywhere
/// or missing everywhere, which a test can see.
/// </remarks>
public static class PortTypeDisplayName
{
    /// <summary>
    /// Names a port type.
    /// </summary>
    /// <param name="type">The port type.</param>
    /// <returns>A localized name.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="type"/> is not a member of <see cref="PortType"/>.
    /// </exception>
    public static string ForType(PortType type) => type switch
    {
        PortType.AprsIs => Strings.Get("PortTypeAprsIs"),
        PortType.Kiss => Strings.Get("PortTypeKiss"),
        PortType.Afsk => Strings.Get("PortTypeAfsk"),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown port type.")
    };

    /// <summary>
    /// Names the type of a port's settings, or "unknown" when the port carries
    /// settings this build does not know.
    /// </summary>
    /// <param name="settings">The port's settings object.</param>
    public static string ForSettingObject(IPortTypeSettings? settings) =>
        settings is null ? Strings.Get("PortTypeUnknown") : ForType(settings.Type);

    /// <summary>
    /// The resource key of the template a new port of this type is named from.
    /// </summary>
    /// <remarks>
    /// The editor and the port list both need this: one to propose a name for a new
    /// port, the other to read the number back out of an existing one. A third port
    /// type used to silently take the KISS template in both, so a new type was named
    /// "KISS Port 4".
    /// </remarks>
    /// <param name="type">The port type.</param>
    /// <returns>The resource key of the name template.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="type"/> is not a member of <see cref="PortType"/>.
    /// </exception>
    public static string DefaultNameTemplate(PortType type) => type switch
    {
        PortType.AprsIs => "DefaultAprsIsPortName",
        PortType.Afsk => "DefaultAfskPortName",
        PortType.Kiss => "DefaultKissPortName",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown port type.")
    };

    /// <summary>
    /// Names a KISS transport settings type.
    /// </summary>
    /// <param name="settingsType">A transport settings type.</param>
    /// <returns>A localized name.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="settingsType"/> is not a known KISS transport settings type.
    /// </exception>
    public static string ForTransportType(Type settingsType)
    {
        ArgumentNullException.ThrowIfNull(settingsType);

        if (settingsType == typeof(TcpKissTransportSettings))
        {
            return Strings.Get("TransportTcp");
        }

        if (settingsType == typeof(BluetoothClassicKissTransportSettings))
        {
            return Strings.Get("TransportBluetoothClassicSpp");
        }

        if (settingsType == typeof(BluetoothLeKissTransportSettings))
        {
            return Strings.Get("TransportBluetoothLe");
        }

        throw new ArgumentOutOfRangeException(
            nameof(settingsType),
            settingsType,
            "Unknown KISS transport settings type.");
    }
}
