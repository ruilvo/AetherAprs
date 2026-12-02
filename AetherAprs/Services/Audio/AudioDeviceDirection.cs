// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Services.Audio;

/// <summary>
/// The direction samples flow through an audio device.
/// </summary>
/// <remarks>
/// The numeric values are explicit because the member's meaning is persisted in
/// the port database; a member may never be reordered without changing it.
/// </remarks>
public enum AudioDeviceDirection
{
    /// <summary>Capture: the device produces samples.</summary>
    Input = 1,

    /// <summary>Playback: the device consumes samples.</summary>
    Output = 2
}
