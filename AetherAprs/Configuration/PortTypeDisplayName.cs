// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Localization;

namespace AetherAprs.Configuration;

/// <summary>
/// The one place a port settings type is turned into the name an operator reads.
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
    /// Names a port settings type or a KISS transport settings type.
    /// </summary>
    /// <param name="settingsType">A settings type, or <see langword="null"/>.</param>
    /// <returns>A localized name, or a localized "unknown" when the type has none.</returns>
    public static string ForType(Type? settingsType)
    {
        if (settingsType is null)
        {
            return Strings.Get("PortTypeUnknown");
        }

        if (settingsType == typeof(AprsIsSettings))
        {
            return Strings.Get("PortTypeAprsIs");
        }

        if (settingsType == typeof(KissSettings))
        {
            return Strings.Get("PortTypeKiss");
        }

        if (settingsType == typeof(AfskSettings))
        {
            return Strings.Get("PortTypeAfsk");
        }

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

        return Strings.Get("PortTypeUnknown");
    }

    /// <summary>
    /// Names the type of a port's settings, or "unknown" when the port carries
    /// settings this build does not know.
    /// </summary>
    /// <param name="settings">The port's settings object.</param>
    public static string ForSettingObject(IPortTypeSettings? settings) =>
        ForType(settings?.GetType());

    /// <summary>
    /// The resource key of the template a new port of this type is named from.
    /// </summary>
    /// <remarks>
    /// The editor and the port list both need this: one to propose a name for a new
    /// port, the other to read the number back out of an existing one. A third port
    /// type used to silently take the KISS template in both, so a new type was named
    /// "KISS Port 4".
    /// </remarks>
    /// <param name="settingsType">A port settings type, or <see langword="null"/>.</param>
    public static string DefaultNameTemplate(Type? settingsType)
    {
        if (settingsType == typeof(AprsIsSettings))
        {
            return "DefaultAprsIsPortName";
        }

        if (settingsType == typeof(AfskSettings))
        {
            return "DefaultAfskPortName";
        }

        return "DefaultKissPortName";
    }
}
