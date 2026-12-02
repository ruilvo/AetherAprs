// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Modems;

/// <summary>
/// What one modem can do, answered from its configuration and its device facts
/// alone (ADR-0005). A capability is a property, not a probe: it is available
/// before the modem is started and never depends on live connection state, which
/// belongs in telemetry instead.
/// </summary>
public sealed record ModemCapabilities
{
    /// <summary>
    /// A modem that decodes no samples itself because the device it talks to
    /// owns the modem, such as a KISS TNC.
    /// </summary>
    public static ModemCapabilities NoLocalDecoder { get; } = new(
        Array.Empty<ModemMode>(),
        minimumSampleRate: null,
        canTransmit: true,
        canKeyTransmitter: false,
        requiresNetworkConnection: false);

    /// <summary>
    /// A modem whose peer is reached over a network session rather than a local
    /// device.
    /// </summary>
    public static ModemCapabilities NetworkLink { get; } = new(
        Array.Empty<ModemMode>(),
        minimumSampleRate: null,
        canTransmit: true,
        canKeyTransmitter: false,
        requiresNetworkConnection: true);

    /// <summary>
    /// Initializes a new instance of <see cref="ModemCapabilities"/>.
    /// </summary>
    /// <param name="supportedModes">
    /// The modes this modem can decode, ordered by preference; empty when it
    /// decodes no samples. The sequence is owned by the modem and never mutated.
    /// </param>
    /// <param name="minimumSampleRate">
    /// The lowest sample rate at which the modem produces symbols (ADR-0017), or
    /// <see langword="null"/> when it decodes no samples and therefore has no floor.
    /// </param>
    /// <param name="canTransmit">
    /// Whether the modem itself can send. The port's transmit permission is a
    /// separate fact owned by <see cref="Configuration.PortConfig.IsTx"/>.
    /// </param>
    /// <param name="canKeyTransmitter">
    /// Whether the modem keys the transmitter physically rather than relying on
    /// the radio's own VOX.
    /// </param>
    /// <param name="requiresNetworkConnection">Whether the modem needs a network session.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="supportedModes"/> is null.
    /// </exception>
    public ModemCapabilities(
        IReadOnlyList<ModemMode> supportedModes,
        SampleRate? minimumSampleRate,
        bool canTransmit,
        bool canKeyTransmitter,
        bool requiresNetworkConnection)
    {
        ArgumentNullException.ThrowIfNull(supportedModes);

        SupportedModes = supportedModes;
        MinimumSampleRate = minimumSampleRate;
        CanTransmit = canTransmit;
        CanKeyTransmitter = canKeyTransmitter;
        RequiresNetworkConnection = requiresNetworkConnection;
    }

    /// <summary>Gets the modes this modem can decode, ordered by preference.</summary>
    public IReadOnlyList<ModemMode> SupportedModes { get; }

    /// <summary>
    /// Gets the lowest sample rate at which this modem produces symbols, or
    /// <see langword="null"/> when it decodes no samples.
    /// </summary>
    public SampleRate? MinimumSampleRate { get; }

    /// <summary>Gets a value indicating whether this modem can send.</summary>
    public bool CanTransmit { get; }

    /// <summary>
    /// Gets a value indicating whether this modem keys the transmitter physically
    /// rather than relying on the radio's own VOX.
    /// </summary>
    public bool CanKeyTransmitter { get; }

    /// <summary>Gets a value indicating whether this modem needs a network session.</summary>
    public bool RequiresNetworkConnection { get; }
}
