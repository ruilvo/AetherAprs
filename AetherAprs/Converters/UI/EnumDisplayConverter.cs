// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Globalization;

using AetherAprs.Configuration;
using AetherAprs.Localization;
using AetherAprs.Models;

using Avalonia.Data.Converters;

namespace AetherAprs.Converters.UI;

public class EnumDisplayConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null)
        {
            return Strings.Get("Default");
        }

        if (value is Type type)
        {
            return PortTypeDisplayName.ForType(type);
        }

        if (value is DynamicBeaconMode mode)
        {
            return mode switch
            {
                DynamicBeaconMode.Walk => Strings.Get("BeaconModeWalk"),
                DynamicBeaconMode.Drive => Strings.Get("BeaconModeDrive"),
                DynamicBeaconMode.Custom => Strings.Get("BeaconModeCustom"),
                _ => mode.ToString()
            };
        }

        if (value is PttMode pttMode)
        {
            return pttMode switch
            {
                PttMode.Vox => Strings.Get("PttModeVox"),
                PttMode.SpeakerMic => Strings.Get("PttModeSpeakerMic"),
                _ => pttMode.ToString()
            };
        }

        return value;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string str)
        {
            // The reverse lookup mirrors PortTypeDisplayName: the same six types, so a
            // round trip through the converter cannot invent a type the forward map
            // does not name.
            return str switch
            {
                _ when str == PortTypeDisplayName.ForType(typeof(AprsIsSettings)) || str == "APRS-IS" => typeof(AprsIsSettings),
                _ when str == PortTypeDisplayName.ForType(typeof(KissSettings)) || str == "KISS" => typeof(KissSettings),
                _ when str == PortTypeDisplayName.ForType(typeof(AfskSettings)) || str == "AFSK" => typeof(AfskSettings),
                _ when str == PortTypeDisplayName.ForType(typeof(TcpKissTransportSettings)) || str == "TCP" => typeof(TcpKissTransportSettings),
                _ when str == PortTypeDisplayName.ForType(typeof(BluetoothClassicKissTransportSettings)) || str == "Bluetooth Classic (SPP)" => typeof(BluetoothClassicKissTransportSettings),
                _ when str == PortTypeDisplayName.ForType(typeof(BluetoothLeKissTransportSettings)) || str == "Bluetooth LE" => typeof(BluetoothLeKissTransportSettings),
                _ => null
            };
        }

        return null;
    }
}
