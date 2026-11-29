// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;

namespace AetherAprs.Services.Ports;

/// <summary>
/// Authoritative in-memory port configuration backed by <see cref="IPortRegistry"/>.
/// Runtime convergence (starting or stopping sessions) belongs to the caller; this
/// type only guarantees that persistence and the published snapshot agree.
/// </summary>
/// <remarks>
/// <para>
/// Every mutation goes through one primitive: read the current snapshot, apply the
/// change, persist the result, replace the snapshot. That sequence is serialized, so
/// a toggle and an edit that arrive together cannot each persist a version of the
/// row that predates the other. Without it, a single-field toggle would write back
/// the settings it read before the edit and the next launch would load them.
/// </para>
/// <para>
/// The write is a full row because it is derived from the authoritative snapshot
/// inside the gate: the values written are exactly the values this service holds, so
/// there is no stale column to preserve. Partial writes would only be needed if two
/// processes could write the same row, which the single runtime writer rules out.
/// </para>
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "SemaphoreSlim allocates a wait handle only when AvailableWaitHandle is read; this gate is only ever awaited, so it owns nothing to release. Disposing it during shutdown while a mutation is in flight would be the race CA1001 exists to prevent.")]
internal sealed class PortConfigurationService(IPortRegistry portRegistry) : IPortConfigurationService
{
    // Guards _ports. Session state is owned and guarded by the session manager.
    private readonly Lock _stateLock = new();

    // Serializes the whole read-modify-persist-publish sequence. A Lock cannot be
    // held across the awaited write, so the mutation gate is a semaphore.
    private readonly SemaphoreSlim _mutationGate = new(1, 1);

    private readonly List<PortConfig> _ports = [];

    public event EventHandler? PortsChanged;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PortConfig> loaded;

        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            loaded = await portRegistry.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _mutationGate.Release();
        }

        lock (_stateLock)
        {
            _ports.Clear();
            _ports.AddRange(loaded.Select(port => port.Clone()));
        }

        RaisePortsChanged();
    }

    public IReadOnlyList<PortConfig> GetPorts()
    {
        lock (_stateLock)
        {
            // Hand out copies: a caller must never be able to mutate the
            // authoritative state by editing a published snapshot.
            return [.. _ports.Select(port => port.Clone())];
        }
    }

    public PortConfig? Find(Guid id)
    {
        lock (_stateLock)
        {
            return _ports.FirstOrDefault(port => port.Id == id)?.Clone();
        }
    }

    public async Task AddAsync(PortConfig port, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(port);

        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Durable-first: never expose a port in memory that was not saved.
            await portRegistry.SaveAsync(port, cancellationToken).ConfigureAwait(false);

            lock (_stateLock)
            {
                _ports.Add(port.Clone());
            }
        }
        finally
        {
            _mutationGate.Release();
        }

        RaisePortsChanged();
    }

    public Task<PortConfig?> UpdateAsync(
        Guid id,
        PortSettingsEdit settings,
        CancellationToken cancellationToken = default) =>
        MutateAsync(
            id,
            current => settings.ApplyTo(current),
            cancellationToken);

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        bool deleted = false;

        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
            {
                if (_ports.All(port => port.Id != id))
                {
                    return false;
                }
            }

            // Durable-first: the row must be gone before the port disappears from the
            // in-memory snapshot.
            await portRegistry.DeleteAsync(id, cancellationToken).ConfigureAwait(false);

            lock (_stateLock)
            {
                PortConfig? stored = _ports.FirstOrDefault(port => port.Id == id);
                if (stored is not null)
                {
                    _ports.Remove(stored);
                    deleted = true;
                }
            }
        }
        finally
        {
            _mutationGate.Release();
        }

        if (deleted)
        {
            RaisePortsChanged();
        }

        return deleted;
    }

    public Task<PortConfig?> SetEnabledAsync(
        Guid id,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        MutateAsync(
            id,
            current => current.IsEnabled == enabled ? null : WithEnabled(current, enabled),
            cancellationToken);

    public Task<PortConfig?> SetShowOnMapAsync(
        Guid id,
        bool showOnMap,
        CancellationToken cancellationToken = default) =>
        MutateAsync(
            id,
            current => current.ShowOnMap == showOnMap ? null : WithShowOnMap(current, showOnMap),
            cancellationToken);

    /// <summary>
    /// Applies <paramref name="mutate"/> to the snapshot this service holds at the
    /// moment of the write, then persists and publishes the result.
    /// </summary>
    /// <param name="id">Port to change.</param>
    /// <param name="mutate">
    /// Produces the replacement, or <see langword="null"/> when the snapshot already
    /// carries the requested value so nothing needs to be written or announced.
    /// </param>
    /// <param name="cancellationToken">Cancels the wait and the write.</param>
    /// <returns>
    /// The published snapshot after the change, or <see langword="null"/> when the
    /// port is no longer configured.
    /// </returns>
    private async Task<PortConfig?> MutateAsync(
        Guid id,
        Func<PortConfig, PortConfig?> mutate,
        CancellationToken cancellationToken)
    {
        bool changed = false;

        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PortConfig? current;
            lock (_stateLock)
            {
                current = _ports.FirstOrDefault(port => port.Id == id)?.Clone();
            }

            if (current is null)
            {
                return null;
            }

            PortConfig? desired = mutate(current);
            if (desired is null)
            {
                return current;
            }

            // Durable-first: a failed write leaves the published snapshot untouched,
            // so the caller's view never claims a state the store does not hold.
            await portRegistry.SaveAsync(desired, cancellationToken).ConfigureAwait(false);

            lock (_stateLock)
            {
                int index = _ports.FindIndex(port => port.Id == id);
                if (index >= 0)
                {
                    _ports[index] = desired.Clone();
                    changed = true;
                }
            }
        }
        finally
        {
            _mutationGate.Release();
        }

        if (changed)
        {
            RaisePortsChanged();
        }

        return Find(id);
    }

    private void RaisePortsChanged() => PortsChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Returns a copy of <paramref name="port"/> that differs only in enablement.</summary>
    private static PortConfig WithEnabled(PortConfig port, bool enabled)
    {
        PortConfig copy = port.Clone();
        copy.IsEnabled = enabled;
        return copy;
    }

    /// <summary>Returns a copy of <paramref name="port"/> that differs only in map visibility.</summary>
    private static PortConfig WithShowOnMap(PortConfig port, bool showOnMap)
    {
        PortConfig copy = port.Clone();
        copy.ShowOnMap = showOnMap;
        return copy;
    }
}
