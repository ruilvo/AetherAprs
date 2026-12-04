// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Configuration;

/// <summary>
/// The address of a radio reached over the network (ADR-0023).
/// </summary>
/// <remarks>
/// An address and a port, and nothing else: the same configuration reaches a radio on
/// the LAN, across a VPN or through a port forward, because the protocol does not
/// distinguish them and neither does this type. Credentials are not here (ADR-0024).
/// </remarks>
public sealed class IcomNetworkLinkSettings : IIcomLinkSettings
{
    /// <summary>The default control port Icom radios listen on.</summary>
    public const int DefaultPort = 50001;

    /// <summary>Longest host name that fits the persisted column.</summary>
    public const int MaxHostLength = 255;

    /// <summary>
    /// Gets or sets the host name or address of the radio.
    /// </summary>
    public string Host
    {
        get;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("Host cannot be empty.", nameof(value));
            }

            field = value;
        }
    } = string.Empty;

    /// <summary>
    /// Gets or sets the UDP port the radio's control channel listens on.
    /// </summary>
    public int Port
    {
        get;
        set
        {
            if (value is < 1 or > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Port must be between 1 and 65535.");
            }

            field = value;
        }
    } = DefaultPort;

    /// <inheritdoc />
    public IIcomLinkSettings Clone() => new IcomNetworkLinkSettings { Host = Host, Port = Port };
}
