// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;

namespace AetherAprs.Transports.Kiss;

/// <summary>
/// Opens a TCP stream for KISS TNCs that expose a TCP server.
/// </summary>
public sealed class TcpKissStreamConnector : IKissStreamConnector
{
    /// <summary>
    /// How long an idle connection is probed before the socket considers the peer
    /// gone. APRS-IS and TCP KISS TNCs send a heartbeated stream, so a minute of
    /// silence is already evidence the peer is not answering.
    /// </summary>
    private static readonly TimeSpan KeepAliveTime = TimeSpan.FromSeconds(60);

    /// <summary>Gap between unanswered probes on an idle connection.</summary>
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Probes a silent connection is allowed to miss before the socket fails. The
    /// product of the three settings (~2 min) bounds how long a vanished peer can
    /// keep pretending to be connected.
    /// </summary>
    private const int KeepAliveRetryCount = 4;

    /// <inheritdoc />
    public KissTransportKind Transport => KissTransportKind.Tcp;

    /// <inheritdoc />
    public Type SettingsType => typeof(TcpKissTransportSettings);

    /// <inheritdoc />
    public bool IsSupported => true;

    /// <inheritdoc />
    public Task<Stream> ConnectAsync(IKissTransportSettings settings, CancellationToken cancellationToken = default) =>
        ConnectAsync(settings, KissConnectionContext.None, cancellationToken);

    /// <inheritdoc />
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The connected client is owned by the returned network stream; every failure path disposes it.")]
    public async Task<Stream> ConnectAsync(
        IKissTransportSettings settings,
        KissConnectionContext context,
        CancellationToken cancellationToken = default)
    {
        context.Report(Transport, KissConnectionStage.PreparingTransport);

        if (settings is not TcpKissTransportSettings tcpSettings)
        {
            string reason = $"Expected {nameof(TcpKissTransportSettings)}, got {settings?.GetType().Name ?? "null"}.";
            context.Report(KissConnectionProgress.Failed(
                Transport,
                KissConnectionStage.PreparingTransport,
                reason));

            throw new ArgumentException(reason, nameof(settings));
        }

        context.Report(Transport, KissConnectionStage.ConnectingTransport);

        TcpClient client = new();
        try
        {
            await client.ConnectAsync(tcpSettings.Host, tcpSettings.Port, cancellationToken).ConfigureAwait(false);
            EnableKeepAlive(client);

            // NetworkStream owns the socket, so disposing the stream closes the
            // client without a wrapper that only forwards every member.
            NetworkStream stream = new(client.Client, ownsSocket: true);
            context.Report(KissConnectionProgress.Ready(Transport));
            return stream;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            context.Report(KissConnectionProgress.Cancelled(Transport, KissConnectionStage.ConnectingTransport));
            throw;
        }
        catch (Exception ex)
        {
            client.Dispose();
            context.Report(KissConnectionProgress.Failed(
                Transport,
                KissConnectionStage.ConnectingTransport,
                ex.Message));
            throw;
        }
    }

    /// <summary>
    /// Turns on TCP keep-alive so a peer that vanished without closing the socket
    /// eventually fails the receive loop instead of leaving the session reading
    /// <c>Connected</c> forever.
    /// </summary>
    /// <remarks>
    /// A half-open connection is invisible to a blocking read: the kernel has no
    /// reason to report an error until it tries to write, and an idle APRS-IS
    /// upload stream does not write often. Keep-alive makes the transport itself
    /// produce the error, which reaches the session as a normal transport fault and
    /// goes through the existing reconnect path.
    /// </remarks>
    private static void EnableKeepAlive(TcpClient client)
    {
        try
        {
            Socket socket = client.Client;
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);

            // The idle time, probe interval and miss count are exposed through the
            // Tcp option level on every supported platform (Windows and Linux, which
            // is what Android uses). A platform that does not support them throws
            // and falls into the catch below.
            socket.SetSocketOption(
                SocketOptionLevel.Tcp,
                SocketOptionName.TcpKeepAliveTime,
                (int)KeepAliveTime.TotalSeconds);
            socket.SetSocketOption(
                SocketOptionLevel.Tcp,
                SocketOptionName.TcpKeepAliveInterval,
                (int)KeepAliveInterval.TotalSeconds);
            socket.SetSocketOption(
                SocketOptionLevel.Tcp,
                SocketOptionName.TcpKeepAliveRetryCount,
                KeepAliveRetryCount);
        }
        catch (Exception exception) when (exception is SocketException or PlatformNotSupportedException)
        {
            // Keep-alive is an enhancement, not a requirement: a platform that
            // refuses the option still has a working connection, and the receive
            // loop reports a real peer failure through the usual fault path.
        }
    }
}
