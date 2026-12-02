// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Globalization;

using AetherAprs.Configuration;
using AetherAprs.Localization;
using AetherAprs.Models;
using AetherAprs.Transports.Kiss;

using Avalonia.Data;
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

        if (value is PortType portType)
        {
            return PortTypeDisplayName.ForType(portType);
        }

        if (value is KissTransportKind transportKind)
        {
            return KissConnectionStatusText.TransportDisplayName(transportKind);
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

    /// <summary>
    /// The converter names a value for display only. A binding that writes back keeps
    /// the value it already holds, so localized text is never parsed back into an
    /// identity.
    /// </summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}
