// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Services.Audio;

/// <summary>
/// Describes the PTT capabilities of a modem keyer.
/// </summary>
/// <param name="CanKey">True if the keyer is physically capable of keying (e.g., speaker routing is available).</param>
/// <param name="Method">The PTT mechanism employed by this keyer.</param>
public sealed record PttCapabilities(bool CanKey, PttMethod Method);
