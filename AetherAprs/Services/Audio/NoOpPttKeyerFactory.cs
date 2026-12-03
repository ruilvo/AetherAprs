// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;

namespace AetherAprs.Services.Audio;

/// <summary>
/// The default <see cref="IPttKeyerFactory"/> for hosts that cannot key a
/// transmitter. Every port gets a <see cref="NoOpPttKeyer"/>, so a missing
/// platform implementation can never key a radio by accident.
/// </summary>
public sealed class NoOpPttKeyerFactory : IPttKeyerFactory
{
    /// <inheritdoc/>
    public bool CanKeyTransmitter => false;

    /// <inheritdoc/>
    public IPttKeyer Create(PttMode mode) => mode switch
    {
        PttMode.Vox or PttMode.SpeakerMic => new NoOpPttKeyer(),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown PTT mode.")
    };
}
