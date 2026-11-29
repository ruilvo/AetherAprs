// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Transports.Kiss;

using Xunit;

namespace AetherAprs.Tests.Transports.Kiss;

public sealed class TcpKissStreamConnectorTests
{
    [Fact]
    public async Task ConnectAsync_WrongSettingsType_ThrowsArgumentException()
    {
        TcpKissStreamConnector connector = new();

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(
            () => connector.ConnectAsync(new BluetoothClassicKissTransportSettings(), TestContext.Current.CancellationToken));

        Assert.Equal("settings", exception.ParamName);
    }

    [Fact]
    public async Task ConnectAsync_WrongSettingsType_ReportsTheStageThatRejectedIt()
    {
        TcpKissStreamConnector connector = new();
        RecordingObserver observer = new();

        await Assert.ThrowsAsync<ArgumentException>(() => connector.ConnectAsync(
            new BluetoothClassicKissTransportSettings(),
            new KissConnectionContext(observer, 1),
            TestContext.Current.CancellationToken));

        Assert.Equal(2, observer.Reports.Count);
        Assert.All(observer.Reports, report => Assert.Equal(KissConnectionStage.PreparingTransport, report.Stage));
        Assert.True(observer.Latest?.IsFailure);
        Assert.Equal(KissTransportKind.Tcp, observer.Latest?.Transport);
    }

    [Fact]
    public async Task ConnectAsync_ReportsPreparingThenConnectingThenReady()
    {
        using System.Net.Sockets.TcpListener listener = new(
            System.Net.IPAddress.Loopback, 0);
        listener.Start();

        try
        {
            ValueTask<System.Net.Sockets.TcpClient> serverTask = listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            TcpKissStreamConnector connector = new();
            RecordingObserver observer = new();

            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            await using Stream stream = (await connector.ConnectAsync(
                new TcpKissTransportSettings { Host = "127.0.0.1", Port = port },
                new KissConnectionContext(observer, 2),
                TestContext.Current.CancellationToken)).ConfigureAwait(false);

            using System.Net.Sockets.TcpClient server = await serverTask.AsTask().WaitAsync(
                TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(
                new[] { KissConnectionStage.PreparingTransport, KissConnectionStage.ConnectingTransport, KissConnectionStage.Ready },
                observer.Stages);
            Assert.All(observer.Reports, report => Assert.Equal(2, report.Attempt));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void SettingsType_IsTcpAndSupported()
    {
        TcpKissStreamConnector connector = new();

        Assert.Equal(typeof(TcpKissTransportSettings), connector.SettingsType);
        Assert.True(connector.IsSupported);
    }

    [Fact]
    public async Task ConnectAsync_ConnectsToLocalListener_ReturnsUsableDuplexStream()
    {
        using System.Net.Sockets.TcpListener listener = new(
            System.Net.IPAddress.Loopback, 0);
        listener.Start();

        try
        {
            ValueTask<System.Net.Sockets.TcpClient> serverTask = listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            TcpKissStreamConnector connector = new();

            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            Stream stream = await connector.ConnectAsync(
                new TcpKissTransportSettings { Host = "127.0.0.1", Port = port },
                TestContext.Current.CancellationToken);

            await using (stream)
            {
                Assert.True(stream.CanRead);
                Assert.True(stream.CanWrite);

                // Server sends a KISS frame; the client stream must read it.
                using System.Net.Sockets.TcpClient server = await serverTask.AsTask().WaitAsync(
                    TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                server.GetStream().Write([0xC0, 0x00, 0x01, 0xC0]);

                byte[] buffer = new byte[4];
                int read = 0;
                while (read < buffer.Length)
                {
                    int n = await stream.ReadAsync(buffer.AsMemory(read), TestContext.Current.CancellationToken);
                    Assert.True(n > 0, "Stream closed before the frame was fully received.");
                    read += n;
                }

                Assert.Equal([0xC0, 0x00, 0x01, 0xC0], buffer);
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ConnectAsync_ConnectionRefused_ThrowsAndDisposesClient()
    {
        // Port 1 on loopback is (practically) guaranteed to be closed.
        TcpKissStreamConnector connector = new();

        await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(() =>
            connector.ConnectAsync(
                new TcpKissTransportSettings { Host = "127.0.0.1", Port = 1 },
                TestContext.Current.CancellationToken));
    }

    private sealed class RecordingObserver : IKissConnectionObserver
    {
        public List<KissConnectionProgress> Reports { get; } = [];

        public KissConnectionProgress? Latest => Reports.Count > 0 ? Reports[^1] : null;

        public IReadOnlyList<KissConnectionStage> Stages
        {
            get
            {
                List<KissConnectionStage> stages = [];
                foreach (KissConnectionProgress report in Reports)
                {
                    stages.Add(report.Stage);
                }

                return stages;
            }
        }

        public void Report(KissConnectionProgress progress) => Reports.Add(progress);
    }
}
