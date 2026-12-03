// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Configuration;

namespace AetherAprs.Services.Audio;

/// <summary>
/// Creates the per-port <see cref="IPttKeyer"/> a modem uses to key its
/// transmitter (ADR-0012). One keyer is built per port, so two ports never fight
/// over the same transmitter, and the modem never knows how keying works.
/// </summary>
public interface IPttKeyerFactory
{
    /// <summary>
    /// Gets a value indicating whether this platform can physically key a
    /// transmitter at all. The port editor reads it to decide whether speaker-mic
    /// keying is an honest option before any port exists.
    /// </summary>
    bool CanKeyTransmitter { get; }

    /// <summary>
    /// Creates the keyer for a port configured with <paramref name="mode"/>.
    /// </summary>
    /// <param name="mode">The keying mechanism the operator selected.</param>
    /// <returns>
    /// A keyer whose <see cref="IPttKeyer.Capabilities"/> describe what it can do.
    /// The caller owns the returned keyer and disposes it with the modem.
    /// </returns>
    IPttKeyer Create(PttMode mode);
}
