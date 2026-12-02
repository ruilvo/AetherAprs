// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.Services.Audio;

/// <summary>
/// Opens audio sessions for ports. Each call produces a session owned by the
/// caller, so two ports never share one device (ADR-0008).
/// </summary>
public interface IAudioSessionFactory
{
    /// <summary>
    /// Opens a capture session.
    /// </summary>
    /// <param name="selection">The device and rate the port asks for.</param>
    /// <param name="cancellationToken">Cancels the open.</param>
    /// <returns>The open session, owned by the caller.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is null.</exception>
    /// <exception cref="AudioDeviceUnavailableException">
    /// Thrown when the requested device cannot be bound.
    /// </exception>
    Task<IAudioCaptureSession> OpenCaptureAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a playback session.
    /// </summary>
    /// <param name="selection">The device and rate the port asks for.</param>
    /// <param name="cancellationToken">Cancels the open.</param>
    /// <returns>The open session, owned by the caller.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is null.</exception>
    /// <exception cref="AudioDeviceUnavailableException">
    /// Thrown when the requested device cannot be bound.
    /// </exception>
    Task<IAudioPlaybackSession> OpenPlaybackAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken = default);
}
