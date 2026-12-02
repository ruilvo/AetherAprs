// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Services.Platform;

/// <summary>
/// How many of the permissions in one request must be granted for the request to
/// count as satisfied.
/// </summary>
public enum PermissionSatisfaction
{
    /// <summary>Every requested permission is required; none of them may be missing.</summary>
    All = 1,

    /// <summary>One granted permission is enough, as for fine or coarse location.</summary>
    Any = 2
}
