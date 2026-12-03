// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Audio;
using AetherAprs.Services.Platform;

using Android.Media;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Android.Services.Platform;

/// <summary>
/// Android per-port implementation of <see cref="IPttKeyer"/> that keys the
/// transmitter by toggling the speaker-mic (voice transmit) audio routing via
/// <see cref="AudioManager"/>. One instance per port; two ports cannot fight
/// over keying.
/// </summary>
/// <remarks>
/// Keying goes through the shared <see cref="AudioTransmitGate"/> and the route
/// observed by <see cref="AudioRoutePlatformSource"/>, so a transmission is
/// refused while audio focus is gone, the route is unknown, or a headset is being
/// unplugged. Each keyer holds its own keyed/focus state, and disposal unkeys if
/// still keyed so a cancelled send cannot leave the transmitter on (ADR-0012).
/// </remarks>
public sealed class AndroidPttKeyer : IPttKeyer
{
    private readonly AudioManager _audioManager = (AudioManager)global::Android.App.Application.Context
        .GetSystemService(global::Android.Content.Context.AudioService)!;
    private readonly AudioRoutePlatformSource _audioRoute;
    private readonly AudioTransmitGate _routeGate;
    private readonly ILogger<AndroidPttKeyer>? _logger;

    private bool _isKeyed;
    private bool _isFocusHeld;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="AndroidPttKeyer"/> class.
    /// </summary>
    /// <param name="audioRoute">The shared audio route observer and focus manager.</param>
    /// <param name="routeGate">The shared transmit gate that guards the audio route.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    /// <exception cref="ArgumentNullException"><paramref name="audioRoute"/> or
    /// <paramref name="routeGate"/> is <see langword="null"/>.</exception>
    public AndroidPttKeyer(
        AudioRoutePlatformSource audioRoute,
        AudioTransmitGate routeGate,
        ILogger<AndroidPttKeyer>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(audioRoute);
        ArgumentNullException.ThrowIfNull(routeGate);

        _audioRoute = audioRoute;
        _routeGate = routeGate;
        _logger = logger;
    }

    /// <inheritdoc/>
    public PttCapabilities Capabilities => new(CanKey: true, PttMethod.SpeakerRouting);

    /// <summary>
    /// Keys the transmitter with audio-route validation. If already keyed, this is idempotent.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="ObjectDisposedException">This keyer has been disposed.</exception>
    /// <exception cref="AudioRouteBlockedException">The audio route does not permit transmission.</exception>
    public Task KeyAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        // If already keyed, idempotent: revalidate the route instead of re-authorizing.
        if (_isKeyed)
        {
            AudioTransmitBlockReason blockReason = _routeGate.CheckBeforeTransmit(_audioRoute.CurrentSnapshot);
            if (blockReason != AudioTransmitBlockReason.None)
            {
                _logger?.LogWarning(
                    "PTT already keyed but audio route no longer permits transmission ({BlockReason}).",
                    blockReason);
                throw new AudioRouteBlockedException(
                    $"PTT already keyed but audio route no longer permits transmission ({blockReason}).",
                    blockReason);
            }

            return Task.CompletedTask;
        }

        // Not yet keyed: acquire audio focus and gate permission.
        if (!_audioRoute.TryAcquireAudioFocus())
        {
            throw new AudioRouteBlockedException(
                "PTT refused: audio focus is not available.",
                AudioTransmitBlockReason.FocusLost);
        }

        AudioTransmitBlockReason reason = _routeGate.TryKey(_audioRoute.CurrentSnapshot);
        if (reason != AudioTransmitBlockReason.None)
        {
            _logger?.LogWarning(
                "PTT refused because the audio route does not permit transmission ({BlockReason}).",
                reason);
            _audioRoute.ReleaseAudioFocus();
            throw new AudioRouteBlockedException(
                $"PTT refused because the audio route does not permit transmission ({reason}).",
                reason);
        }

        _isFocusHeld = true;

        // Mark keyed before touching the platform: if the audio manager rejects the
        // routing, the caller's finally still unkeys and releases the focus it holds.
        _isKeyed = true;
        Engage();

        return Task.CompletedTask;
    }

    /// <summary>
    /// Unkeys the transmitter. If not keyed, this is a no-op.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="ObjectDisposedException">This keyer has been disposed.</exception>
    public Task UnkeyAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        if (_isKeyed)
        {
            Release();
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Disposes this keyer and unkeys if still keyed (safety-critical: no stuck PTT).
    /// </summary>
    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;

        // Safety-critical: always unkey on disposal, and release audio focus even if
        // the platform refuses to restore the speaker route.
        if (_isKeyed)
        {
            Release();
        }
        else if (_isFocusHeld)
        {
            _isFocusHeld = false;
            _audioRoute.ReleaseAudioFocus();
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Keys the transmitter by setting audio mode and speaker-on.
    /// </summary>
    private void Engage()
    {
#pragma warning disable CA1422 // SpeakerphoneOn is deprecated on API 31+; no direct PTT replacement.
        _audioManager.Mode = Mode.InCommunication;
        _audioManager.SpeakerphoneOn = true;
#pragma warning restore CA1422
    }

    /// <summary>
    /// Unkeys the transmitter and releases audio focus if held.
    /// </summary>
    private void Release()
    {
        // Clear the gate and focus first, so a platform refusal to restore the speaker
        // route cannot leave the transmit gate keyed or the focus held.
        _routeGate.Release();

        if (_isFocusHeld)
        {
            _isFocusHeld = false;
            _audioRoute.ReleaseAudioFocus();
        }

        try
        {
#pragma warning disable CA1422 // SpeakerphoneOn is deprecated on API 31+; no direct PTT replacement.
            _audioManager.SpeakerphoneOn = false;
            _audioManager.Mode = Mode.Normal;
#pragma warning restore CA1422
        }
        finally
        {
            _isKeyed = false;
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
