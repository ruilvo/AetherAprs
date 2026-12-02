// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Modems;
using AetherAprs.Services.Ports;
using AetherAprs.Tests.Helpers;

using Xunit;

namespace AetherAprs.Tests.Services.Ports;

/// <summary>
/// A start outcome is a closed set with stored numeric values, and a refusal to do
/// the work (<see cref="PortSessionStartOutcome.AlreadyRunning"/>) is not success.
/// </summary>
public sealed class PortSessionStartOutcomeTests
{
    [Fact]
    public void EveryOutcome_HasAnExplicitNumericValue()
    {
        Assert.Equal(1, (int)PortSessionStartOutcome.Started);
        Assert.Equal(2, (int)PortSessionStartOutcome.AlreadyRunning);
        Assert.Equal(3, (int)PortSessionStartOutcome.Cancelled);
        Assert.Equal(4, (int)PortSessionStartOutcome.Failed);
    }

    [Fact]
    public async Task AlreadyRunning_IsNotSuccess()
    {
        PortConfig port = CreateKissPort();
        await using PortSessionManager manager = TestSessionManager.Create(
            new ModemFactory(() => new ScriptedModem()));

        PortSessionStartResult first = await manager.StartAsync(
            port,
            TestContext.Current.CancellationToken);
        PortSessionStartResult second = await manager.StartAsync(
            port,
            TestContext.Current.CancellationToken);

        Assert.Equal(PortSessionStartOutcome.Started, first.Outcome);
        Assert.Equal(PortSessionStartOutcome.AlreadyRunning, second.Outcome);

        PortSessionController controller = new(new SinglePortConfiguration(port), manager);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ConnectAsync(port.Id, attempt: 1, TestContext.Current.CancellationToken));
    }

    private static PortConfig CreateKissPort() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Outcome",
        IsEnabled = false,
        IsRx = true,
        IsTx = true,
        TypeSettings = new KissSettings
        {
            Transport = new TcpKissTransportSettings { Host = "127.0.0.1", Port = 8001 }
        }
    };

    private sealed class SinglePortConfiguration(PortConfig port) : IPortConfigurationSource
    {
        public IReadOnlyList<PortConfig> GetPorts() => [port];

        public PortConfig? Find(Guid id) => id == port.Id ? port : null;
    }

    private sealed class ModemFactory(Func<IPortModem> create) : IModemFactory
    {
        public Task<IPortModem> CreateAsync(
            PortConfig port,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(create());
        }
    }

    private sealed class ScriptedModem : IPortModem
    {
        public string TransportName => "Scripted";

        public ModemCapabilities Capabilities => ModemCapabilities.NoLocalDecoder;

        public ModemStatistics? Statistics => null;

        public event EventHandler<AprsPacket>? PacketReceived;

        public event EventHandler<Exception>? ReceiveError;

        public void Start()
        {
        }

        public Task StopAsync() => Task.CompletedTask;

        public Task SendAsync(AprsPacket packet, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void RaisePacketReceived(AprsPacket packet) => PacketReceived?.Invoke(this, packet);

        public void RaiseReceiveError(Exception exception) => ReceiveError?.Invoke(this, exception);
    }
}
