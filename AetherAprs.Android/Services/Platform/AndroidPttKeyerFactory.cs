// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Platform;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Android.Services.Platform;

/// <summary>
/// Android implementation of <see cref="IPttKeyerFactory"/> (ADR-0012). VOX ports
/// get a <see cref="NoOpPttKeyer"/> (the radio keys itself); speaker-mic ports get a
/// per-port <see cref="AndroidPttKeyer"/> that toggles the platform's voice-transmit
/// routing.
/// </summary>
public sealed class AndroidPttKeyerFactory(
    AudioRoutePlatformSource audioRoute,
    AudioTransmitGate routeGate,
    ILoggerFactory? loggerFactory = null) : IPttKeyerFactory
{
    /// <inheritdoc/>
    public bool CanKeyTransmitter => true;

    /// <inheritdoc/>
    public IPttKeyer Create(PttMode mode) => mode switch
    {
        PttMode.Vox => new NoOpPttKeyer(),
        PttMode.SpeakerMic => new AndroidPttKeyer(
            audioRoute,
            routeGate,
            loggerFactory?.CreateLogger<AndroidPttKeyer>()),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown PTT mode.")
    };
}
