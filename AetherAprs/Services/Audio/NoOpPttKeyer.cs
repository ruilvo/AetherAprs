// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.Services.Audio;

/// <summary>
/// A no-op <see cref="IPttKeyer"/> for platforms that cannot key a transmitter,
/// or for a port configured for VOX (the radio keys itself).
/// </summary>
public sealed class NoOpPttKeyer : IPttKeyer
{
    private static readonly PttCapabilities NoOpCapabilities = new(CanKey: false, PttMethod.None);

    /// <inheritdoc/>
    public PttCapabilities Capabilities => NoOpCapabilities;

    /// <inheritdoc/>
    public Task KeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task UnkeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
