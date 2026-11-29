// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Factories.Packets;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Models.Objects;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Ports;
using AetherAprs.Services.Transmission;

using Geo;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Objects;

/// <summary>
/// Manages the lifecycle of APRS objects: create/update, kill, and list.
/// Transmits through <see cref="IOutboundBroadcast"/>, which also records the
/// history row; reads via <see cref="IPacketQueryService"/>.
/// </summary>
public sealed class ObjectService(
    IOutboundBroadcast outboundBroadcast,
    IPacketQueryService packetQueryService,
    IConfigurationService configurationService,
    IAprsPortSettingsResolver portSettingsResolver,
    IPacketFactory packetFactory,
    ILogger<ObjectService> logger) : IObjectService
{
    private readonly IOutboundBroadcast _outboundBroadcast = outboundBroadcast;
    private readonly IPacketQueryService _packetQueryService = packetQueryService;
    private readonly IConfigurationService _configurationService = configurationService;
    private readonly IAprsPortSettingsResolver _portSettingsResolver = portSettingsResolver;
    private readonly IPacketFactory _packetFactory = packetFactory;
    private readonly ILogger<ObjectService> _logger = logger;

    public async Task CreateOrUpdateAsync(
        string name,
        Coordinate location,
        SymbolTable symbolTable,
        SymbolCode symbolCode,
        string? comment = null,
        CancellationToken cancellationToken = default)
    {
        ObjectPacket packet = BuildPacket(name, location, symbolTable, symbolCode, isLive: true, comment);
        await TransmitAsync(packet, cancellationToken).ConfigureAwait(false);
    }

    public async Task KillAsync(string name, CancellationToken cancellationToken = default)
    {
        // Find the most recent packet for this object name to reuse its last
        // known position, symbol, and comment on the killed report.
        IReadOnlyList<PacketRecord> objects = await _packetQueryService.GetMostRecentObjectsAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        PacketRecord? existing = objects.FirstOrDefault(p =>
            p.Object != null &&
            string.Equals(p.Object.Name, name, StringComparison.Ordinal));

        if (existing?.Object is null)
        {
            // Nothing was received from this object, so a killed report cannot reuse
            // its last position. The reason is a domain state, not a message.
            throw new BroadcastFailedException(BroadcastFailure.UnknownObject);
        }

        ObjectPacket packet = BuildPacket(
            name,
            existing.Object.Location,
            existing.Object.SymbolTable,
            existing.Object.SymbolCode,
            isLive: false,
            existing.Object.Comment);

        await TransmitAsync(packet, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ObjectPacket>> GetObjectsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PacketRecord> records = await _packetQueryService.GetMostRecentObjectsAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        List<ObjectPacket> result = [with(records.Count)];
        foreach (PacketRecord record in records)
        {
            if (PacketRecordMapper.MapToPacket(record, _logger) is ObjectPacket packet)
            {
                result.Add(packet);
            }
        }

        return result;
    }

    private ObjectPacket BuildPacket(
        string name,
        Coordinate location,
        SymbolTable symbolTable,
        SymbolCode symbolCode,
        bool isLive,
        string? comment)
    {
        string baseCallsign = _configurationService.Current.Aprs.Callsign;
        string callsignString = _portSettingsResolver.GetCallsign(baseCallsign);

        return _packetFactory.CreateObjectPacket(
            callsignString,
            name,
            location,
            symbolTable,
            symbolCode,
            isLive,
            comment);
    }

    private async Task TransmitAsync(ObjectPacket packet, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PortConfig> ports = _outboundBroadcast.EnabledTransmitPorts();
        if (ports.Count == 0)
        {
            throw new BroadcastFailedException(BroadcastFailure.NoTransmitRoute);
        }

        OutboundBroadcastResult result = await _outboundBroadcast
            .SendAsync(packet, ports, cancellationToken)
            .ConfigureAwait(false);
        if (!result.AnySent)
        {
            throw new BroadcastFailedException(BroadcastFailure.TransmissionRejected);
        }

        _logger.LogInformation(
            "Transmitted {State} object {Name} on {PortNames}",
            packet.IsLive ? "live" : "killed",
            packet.Name,
            string.Join(", ", result.SentPortNames));
    }
}
