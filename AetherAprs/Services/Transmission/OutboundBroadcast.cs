// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Ports;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Transmission;

/// <summary>One route that refused a packet.</summary>
/// <param name="Port">The port that refused it.</param>
/// <param name="Error">Why the transport or the history write failed.</param>
public sealed record OutboundPortFailure(PortConfig Port, Exception Error);

/// <summary>What one broadcast did on every route it was given.</summary>
/// <param name="SentPorts">The ports that accepted the packet, in the order they were tried.</param>
/// <param name="Failures">The routes that refused it, with the reason.</param>
public sealed record OutboundBroadcastResult(
    IReadOnlyList<PortConfig> SentPorts,
    IReadOnlyList<OutboundPortFailure> Failures)
{
    /// <summary>Names of the ports that accepted the packet, in the order they were tried.</summary>
    public IReadOnlyList<string> SentPortNames => [.. SentPorts.Select(port => port.Name)];

    /// <summary>True when at least one route accepted the packet.</summary>
    public bool AnySent => SentPorts.Count > 0;
}

/// <summary>
/// Transmits one outbound packet on every route the caller hands it and records
/// the history row for what actually went out.
/// </summary>
/// <remarks>
/// Every producer of outbound traffic goes through this one path, so the order of
/// "record" against "transmit" is decided once instead of by each feature:
/// <list type="bullet">
///   <item>
///     <description>
///     A broadcast is history: the row is written after the port accepts the
///     packet, because a row for a packet that was never transmitted would claim
///     something happened that did not.
///     </description>
///   </item>
///   <item>
///     <description>
///     A logical message is durable work: its single history row is written before
///     the first attempt leaves the process, and the outbox row stays the owner of
///     the delivery state from then on.
///     </description>
///   </item>
/// </list>
/// A failure on one route never aborts the others. The packet may already be on
/// the air, so the remaining routes still get their chance and the caller receives
/// every failure instead of only the first one.
/// </remarks>
public interface IOutboundBroadcast
{
    /// <summary>
    /// Snapshots the ports that can transmit right now. The caller takes the
    /// snapshot once and passes it to the broadcast, so a port enabled in between
    /// cannot change what the caller already decided.
    /// </summary>
    IReadOnlyList<PortConfig> EnabledTransmitPorts();

    /// <summary>
    /// Transmits the packet on every given route and records one history row per
    /// route that accepted it.
    /// </summary>
    /// <param name="packet">The packet to transmit.</param>
    /// <param name="ports">The routes to try, in order.</param>
    /// <param name="cancellationToken">Stops the remaining routes.</param>
    Task<OutboundBroadcastResult> SendAsync(
        AprsPacket packet,
        IReadOnlyList<PortConfig> ports,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Transmits one attempt of a logical message on every given route. The single
    /// history row is recorded before the first attempt; later attempts reuse it.
    /// </summary>
    /// <param name="packet">The message packet, including its wire number.</param>
    /// <param name="logicalId">The durable identity the history row joins on.</param>
    /// <param name="ports">The routes to try, in order.</param>
    /// <param name="cancellationToken">Stops the remaining routes.</param>
    Task<OutboundBroadcastResult> SendMessageAsync(
        MessagePacket packet,
        Guid logicalId,
        IReadOnlyList<PortConfig> ports,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The single outbound transmission path: send, then record what was sent.
/// </summary>
internal sealed class OutboundBroadcast(
    IPortService portService,
    IPacketStorageService packetStorage,
    ILogger<OutboundBroadcast> logger) : IOutboundBroadcast
{
    public IReadOnlyList<PortConfig> EnabledTransmitPorts() =>
        [.. portService.Ports.Where(port => port.IsEnabled && port.IsTx)];

    public Task<OutboundBroadcastResult> SendAsync(
        AprsPacket packet,
        IReadOnlyList<PortConfig> ports,
        CancellationToken cancellationToken = default) =>
        BroadcastAsync(
            packet,
            ports,
            recordPerPort: true,
            beforeFirstTransmission: null,
            cancellationToken);

    public Task<OutboundBroadcastResult> SendMessageAsync(
        MessagePacket packet,
        Guid logicalId,
        IReadOnlyList<PortConfig> ports,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return BroadcastAsync(
            packet,
            ports,
            recordPerPort: false,
            beforeFirstTransmission: (port, token) => packetStorage.RecordOutboundMessageAsync(
                packet,
                port.Id,
                logicalId,
                token),
            cancellationToken);
    }

    private async Task<OutboundBroadcastResult> BroadcastAsync(
        AprsPacket packet,
        IReadOnlyList<PortConfig> ports,
        bool recordPerPort,
        Func<PortConfig, CancellationToken, Task>? beforeFirstTransmission,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(ports);

        List<PortConfig> sentPorts = [with(ports.Count)];
        List<OutboundPortFailure> failures = [with(ports.Count)];

        foreach (PortConfig port in ports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (beforeFirstTransmission is not null)
                {
                    // Runs on the first route only: one row per logical message.
                    await beforeFirstTransmission(port, cancellationToken).ConfigureAwait(false);
                    beforeFirstTransmission = null;
                }

                await portService.SendPacketAsync(port.Id, packet).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures.Add(new OutboundPortFailure(port, exception));
                logger.LogError(
                    exception,
                    "Failed to transmit {PacketType} on port {PortName}.",
                    packet.GetType().Name,
                    port.Name);
                continue;
            }

            sentPorts.Add(port);

            if (recordPerPort)
            {
                await RecordHistoryAsync(packet, port, cancellationToken).ConfigureAwait(false);
            }
        }

        return new OutboundBroadcastResult(sentPorts, failures);
    }

    /// <summary>
    /// Records the history row of a packet that is already on the air.
    /// </summary>
    /// <remarks>
    /// A history write happens after the transmission it describes, so it cannot be
    /// undone and cannot be reported as a transmission failure. The loss is logged
    /// and the broadcast keeps its record of what actually went out.
    /// </remarks>
    private async Task RecordHistoryAsync(
        AprsPacket packet,
        PortConfig port,
        CancellationToken cancellationToken)
    {
        try
        {
            await packetStorage
                .StorePacketAsync(packet, port.Id, isOutbound: true, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Transmitted {PacketType} on port {PortName} but could not record it in history.",
                packet.GetType().Name,
                port.Name);
        }
    }
}
