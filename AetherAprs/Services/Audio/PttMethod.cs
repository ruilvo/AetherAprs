// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Services.Audio;

/// <summary>
/// The physical PTT mechanism available on a modem.
/// </summary>
public enum PttMethod
{
    /// <summary>
    /// No PTT mechanism.
    /// </summary>
    None = 0,

    /// <summary>
    /// Speaker routing and audio focus (Android speaker-mic mode).
    /// </summary>
    SpeakerRouting = 1,

    /// <summary>
    /// CAT (Computer-Aided Transceiver) command protocol.
    /// </summary>
    Cat = 2,

    /// <summary>
    /// Serial port DTR/RTS signal.
    /// </summary>
    Serial = 3
}
