// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Modems;
using AetherAprs.Services.Contracts;
using AetherAprs.Transports.Kiss;

namespace AetherAprs.Services.Ports;

/// <summary>Outcome of a request to stop a port's modem session.</summary>
public enum PortSessionStopStatus
{
    /// <summary>The session was torn down and its modem disposed.</summary>
    Stopped,

    /// <summary>The port had no running session.</summary>
    NotRunning,

    /// <summary>The session was removed, but stopping or disposing its modem failed.</summary>
    Failed
}

/// <summary>
/// Result of stopping a port session. A failed stop still releases the port, so a
/// later start is never blocked by a modem that refused to shut down cleanly.
/// </summary>
public sealed class PortSessionStopResult
{
    private PortSessionStopResult(
        Guid portId,
        PortSessionStopStatus status,
        Exception? error = null,
        bool sendDrainTimedOut = false)
    {
        PortId = portId;
        Status = status;
        Error = error;
        SendDrainTimedOut = sendDrainTimedOut;
    }

    public Guid PortId { get; }

    public PortSessionStopStatus Status { get; }

    /// <summary>The original failure, when stopping or disposal reported one.</summary>
    public Exception? Error { get; }

    /// <summary>
    /// <see langword="true"/> when an in-flight send did not finish within the
    /// drain deadline and the modem was disposed while that send was outstanding.
    /// </summary>
    public bool SendDrainTimedOut { get; }

    public static PortSessionStopResult Stopped(Guid portId, bool sendDrainTimedOut = false) =>
        new(portId, PortSessionStopStatus.Stopped, sendDrainTimedOut: sendDrainTimedOut);

    public static PortSessionStopResult NotRunning(Guid portId) =>
        new(portId, PortSessionStopStatus.NotRunning);

    public static PortSessionStopResult Failed(Guid portId, Exception error, bool sendDrainTimedOut = false) =>
        new(portId, PortSessionStopStatus.Failed, error, sendDrainTimedOut);
}

/// <summary>Outcome of a send attempt against a port's running session.</summary>
public enum PortSessionSendStatus
{
    /// <summary>The modem accepted the packet.</summary>
    Sent,

    /// <summary>The port had no session able to send, so nothing was written.</summary>
    NotRunning
}

/// <summary>
/// Owns running modem sessions: their lifecycle, start and stop gates, send
/// leases, and disposal.
/// </summary>
/// <remarks>
/// <para>
/// A session is never handed out. Callers can start, stop, and send, so no code
/// outside this type can touch a modem while another call is tearing it down.
/// </para>
/// <para>
/// Starts and stops for one port are serialized by a per-port gate, so two
/// concurrent starts cannot both create a modem. A send takes a lease for the
/// duration of the modem call, and a stop waits for outstanding leases before it
/// disposes the modem, so a send never writes through a disposed transport.
/// </para>
/// </remarks>
public interface IPortSessionManager : IAsyncDisposable
{
    /// <summary>Raised after a packet has been received and parsed by a modem.</summary>
    event EventHandler<PortPacketReceivedEventArgs>? PacketReceived;

    /// <summary>Raised when a running modem reports a receive-side fault.</summary>
    event EventHandler<PortTransportFaultEventArgs>? TransportFaulted;

    /// <summary>
    /// Raised when a start attempt reaches, or fails to reach, a connection stage.
    /// Only a KISS port reports one, because only it negotiates a transport.
    /// </summary>
    event EventHandler<PortConnectionProgressEventArgs>? ConnectionProgress;

    /// <summary>Whether the port is live and able to send.</summary>
    bool IsRunning(Guid portId);

    /// <summary>
    /// The one liveness value for the port: <see cref="PortSessionLiveness.NotRunning"/>,
    /// <see cref="PortSessionLiveness.Live"/> or <see cref="PortSessionLiveness.Stopping"/>.
    /// </summary>
    PortSessionLiveness GetLiveness(Guid portId);

    /// <summary>
    /// Number of sessions ever installed for the port while its runtime slot exists.
    /// It changes whenever a session is (re)started, so a consumer can capture it when
    /// work is queued and compare it before transmitting: a mismatch means the work
    /// belongs to a connection that is gone and must not be replayed on the new one.
    /// Zero when the port has no runtime state.
    /// </summary>
    long GetSessionGeneration(Guid portId);

    /// <summary>
    /// The most recent connection report for the port, or <see langword="null"/>
    /// when it has never attempted a KISS connection. A reader that missed the event
    /// can still name the stage a failed connect stopped at.
    /// </summary>
    KissConnectionProgress? GetConnectionProgress(Guid portId);

    /// <summary>
    /// The statistics snapshot of the port's running modem, or
    /// <see langword="null"/> when the port has no session or its modem decodes no
    /// audio and therefore has no receiver to report on.
    /// </summary>
    ModemStatistics? GetStatistics(Guid portId);

    /// <summary>
    /// Starts a session for the port, or reports why it could not be started.
    /// </summary>
    /// <remarks>
    /// The port is configuration, not intent: this method starts a modem but never
    /// persists anything, so supervision can reconnect a port whose persisted
    /// enablement it must not change.
    /// </remarks>
    Task<PortSessionStartResult> StartAsync(PortConfig port, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a session for the port and tells the transport which supervised
    /// attempt this is.
    /// </summary>
    /// <param name="port">The port configuration to start.</param>
    /// <param name="attempt">
    /// One-based attempt number from the only retry counter, the coordinator's. The
    /// caller owns the sequence; the manager never invents or resets it.
    /// </param>
    /// <param name="cancellationToken">Aborts a transport that is still opening.</param>
    Task<PortSessionStartResult> StartAsync(
        PortConfig port,
        int attempt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops the port's session, waiting up to <paramref name="sendDrainTimeout"/>
    /// for in-flight sends before the modem is disposed.
    /// </summary>
    Task<PortSessionStopResult> StopAsync(
        Guid portId,
        TimeSpan? sendDrainTimeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops the port's session and discards its per-port runtime state, leaving no
    /// gate or session behind for a port that is no longer configured.
    /// </summary>
    Task<PortSessionStopResult> RemoveAsync(Guid portId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a packet through the port's running session.
    /// </summary>
    /// <returns>
    /// <see cref="PortSessionSendStatus.NotRunning"/> when there is no usable
    /// session; transport failures propagate to the caller.
    /// </returns>
    Task<PortSessionSendStatus> SendAsync(
        Guid portId,
        AprsPacket packet,
        CancellationToken cancellationToken = default);
}
