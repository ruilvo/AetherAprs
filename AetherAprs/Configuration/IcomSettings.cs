// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Modems;

namespace AetherAprs.Configuration;

/// <summary>
/// Icom radio port-specific configuration (ADR-0020).
/// </summary>
/// <remarks>
/// Mirrors <see cref="KissSettings"/>' shape: a port type carrying a polymorphic
/// link (network now, USB in M7) rather than a flat set of fields. The audio path
/// this port feeds is the shared modem, so the mode is the same
/// <see cref="ModemMode"/> enum a soundcard port uses (ADR-0020, ADR-0007).
/// </remarks>
public sealed class IcomSettings : IPortTypeSettings
{
    /// <summary>
    /// The modem mode an Icom port decodes and transmits by default.
    /// </summary>
    public static ModemMode DefaultMode => ModemMode.Bell202_1200;

    /// <summary>
    /// Gets or sets the modem mode this port runs, exactly like a soundcard port.
    /// </summary>
    public ModemMode Mode
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown modem mode.");
            }

            field = value;
        }
    } = DefaultMode;

    /// <summary>
    /// Gets or sets how the radio is reached. Network now; USB in M7 (ADR-0020, ADR-0027).
    /// </summary>
    public IIcomLinkSettings? Link { get; set; }

    /// <inheritdoc />
    public PortType Type => PortType.Icom;

    /// <inheritdoc />
    public IPortTypeSettings Clone() => new IcomSettings
    {
        Mode = Mode,
        Link = Link?.Clone()
    };
}
