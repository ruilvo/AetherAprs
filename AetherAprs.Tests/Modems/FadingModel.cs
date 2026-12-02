// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Tests.Modems;

/// <summary>
/// The multipath shape a <see cref="ChannelModel"/> applies. It is a test-only
/// vocabulary, so the members are named for the channel they describe.
/// </summary>
public enum FadingModel
{
    /// <summary>No multipath: the signal arrives over one path only.</summary>
    None = 0,

    /// <summary>
    /// A second path, delayed and attenuated, summed onto the first. It is static:
    /// the phase between the two paths does not change over a burst.
    /// </summary>
    TwoTap = 1,
}
