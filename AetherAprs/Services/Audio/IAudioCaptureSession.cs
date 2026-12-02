// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Services.Audio;

/// <summary>
/// One port's open capture device, owned by that port alone (ADR-0008).
/// </summary>
/// <remarks>
/// The session reports what the platform actually bound rather than what was
/// requested, so per-port device selection is a fact that can be checked instead
/// of an intention that can quietly fail.
/// </remarks>
public interface IAudioCaptureSession : IAsyncDisposable
{
    /// <summary>Gets the sample rate the session actually runs at.</summary>
    SampleRate SampleRate { get; }

    /// <summary>Gets the channel count the session actually delivers.</summary>
    int ChannelCount { get; }

    /// <summary>Gets the device the platform actually routed capture to.</summary>
    AudioDeviceId BoundDevice { get; }

    /// <summary>
    /// Reads the next block of mono samples from the device, waiting for one when
    /// none is buffered.
    /// </summary>
    /// <param name="buffer">The buffer to fill.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>
    /// The number of samples written to the front of <paramref name="buffer"/>, or
    /// zero when the device produced no more samples.
    /// </returns>
    ValueTask<int> ReadAsync(Memory<float> buffer, CancellationToken cancellationToken = default);
}
