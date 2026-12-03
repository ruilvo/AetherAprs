// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.Services.Audio;

/// <summary>
/// Per-port keyer that manages PTT (Push-to-Talk) operations asynchronously.
/// One keyer instance is owned by each modem; multiple ports do not compete for keying.
/// </summary>
public interface IPttKeyer : IAsyncDisposable
{
    /// <summary>
    /// Gets the PTT capabilities of this keyer.
    /// </summary>
    PttCapabilities Capabilities { get; }

    /// <summary>
    /// Asynchronously engages the PTT key (e.g., acquires audio focus, sets speaker routing).
    /// Calling this multiple times is idempotent; the second call does not error.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous key operation.</returns>
    Task KeyAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously releases the PTT key (e.g., releases audio focus, restores normal routing).
    /// Calling this without a prior <see cref="KeyAsync"/> is a no-op; it does not error.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous unkey operation.</returns>
    Task UnkeyAsync(CancellationToken cancellationToken = default);
}
