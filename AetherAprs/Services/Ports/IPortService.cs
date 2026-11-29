// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Contracts;

namespace AetherAprs.Services.Ports;

/// <summary>
/// The feature layer's entry point for configured ports and outbound packets.
/// </summary>
/// <remarks>
/// This interface deliberately exposes neither telemetry nor a bulk stop: reading
/// what a port is doing belongs to <see cref="IRuntimePortTelemetry"/>, and stopping
/// every port belongs to <see cref="IPortSessionSupervisor"/>. Keeping both off this
/// façade leaves one owner per piece of state.
/// </remarks>
public interface IPortService : IAsyncDisposable
{
    IReadOnlyList<PortConfig> Ports { get; }

    Task InitializeAsync(CancellationToken cancellationToken = default);

    event EventHandler? PortsChanged;

    event EventHandler<PortPacketReceivedEventArgs>? PacketReceived;

    Task AddPortAsync(PortConfig port);

    /// <summary>
    /// Applies an editor's settings to an existing port and converges the running
    /// session to the result.
    /// </summary>
    /// <remarks>
    /// Only the fields in <paramref name="settings"/> change. Enablement is the
    /// operator's separate intent, owned by <see cref="SetPortEnabledAsync"/>, so an
    /// edit can never revert a toggle that landed while the form was open.
    /// </remarks>
    Task UpdatePortAsync(Guid id, PortSettingsEdit settings);

    Task RemovePortAsync(Guid id);

    Task SetPortEnabledAsync(Guid id, bool enabled);

    Task SetPortShowOnMapAsync(Guid id, bool showOnMap);

    Task SendPacketAsync(Guid id, AprsPacket packet);
}
