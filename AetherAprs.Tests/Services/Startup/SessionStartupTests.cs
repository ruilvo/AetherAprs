// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Services.Lifecycle;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Services.Startup;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Services.Startup;

public sealed class SessionStartupTests
{
    [Fact]
    public async Task StartAsync_ArmsEveryEnabledPort_AndHoldsTheForegroundService()
    {
        PortConfig enabled = CreatePort("Enabled", enabled: true);
        PortConfig disabled = CreatePort("Disabled", enabled: false);
        IPortService portService = CreatePortService(enabled, disabled);
        FakeKeepAliveService keepAlive = new();

        await using SessionCoordinator coordinator = CreateCoordinator();
        await using PortKeepAliveCoordinator portKeepAlive = new(
            coordinator,
            keepAlive,
            NullLogger<PortKeepAliveCoordinator>.Instance);
        await using SessionCoordinatorTelemetryBridge bridge = CreateBridge(portService, coordinator);
        SessionStartup startup = new(
            portService,
            coordinator,
            portKeepAlive,
            bridge,
            NullLogger<SessionStartup>.Instance);

        await startup.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(coordinator.Intent.IsArmed);
        Assert.True(coordinator.Intent.Includes(enabled.Id));
        Assert.False(coordinator.Intent.Includes(disabled.Id));

        // A cold launch with an enabled port must hold the foreground service, or
        // Android may kill the process while the modem is connecting.
        Assert.Contains(KeepAliveReason.Ports, keepAlive.Acquired);
    }

    [Fact]
    public async Task StartAsync_WithoutEnabledPorts_LeavesTheSessionDisarmedAndReleasesTheHold()
    {
        IPortService portService = CreatePortService(CreatePort("Disabled", enabled: false));
        FakeKeepAliveService keepAlive = new();

        await using SessionCoordinator coordinator = CreateCoordinator();
        await using PortKeepAliveCoordinator portKeepAlive = new(
            coordinator,
            keepAlive,
            NullLogger<PortKeepAliveCoordinator>.Instance);
        await using SessionCoordinatorTelemetryBridge bridge = CreateBridge(portService, coordinator);
        SessionStartup startup = new(
            portService,
            coordinator,
            portKeepAlive,
            bridge,
            NullLogger<SessionStartup>.Instance);

        await startup.StartAsync(TestContext.Current.CancellationToken);

        Assert.False(coordinator.Intent.IsArmed);
        Assert.Equal(SessionLifecycleState.Stopped, coordinator.State);
        Assert.DoesNotContain(KeepAliveReason.Ports, keepAlive.Acquired);
    }

    private static SessionCoordinator CreateCoordinator()
    {
        ISessionPortController controller = Substitute.For<ISessionPortController>();
        controller.ConnectAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        controller.IsLive(Arg.Any<Guid>()).Returns(true);

        ISessionStateStore store = Substitute.For<ISessionStateStore>();
        store.LoadAsync(Arg.Any<CancellationToken>())
            .Returns((SessionSnapshot?)null);

        return new SessionCoordinator(
            controller,
            store,
            logger: NullLogger<SessionCoordinator>.Instance,
            diagnosticPersistInterval: TimeSpan.Zero);
    }

    private static SessionCoordinatorTelemetryBridge CreateBridge(
        IPortService portService,
        SessionCoordinator coordinator) =>
        new(
            portService,
            Substitute.For<IRuntimePortTelemetry>(),
            coordinator,
            NullLogger<SessionCoordinatorTelemetryBridge>.Instance);

    private static IPortService CreatePortService(params PortConfig[] ports)
    {
        IPortService portService = Substitute.For<IPortService>();
        portService.Ports.Returns(ports);
        return portService;
    }

    private static PortConfig CreatePort(string name, bool enabled) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            IsEnabled = enabled,
            TypeSettings = new KissSettings { Transport = new TcpKissTransportSettings() }
        };

    private sealed class FakeKeepAliveService : IKeepAliveService
    {
        public List<KeepAliveReason> Acquired { get; } = [];

        public List<KeepAliveReason> Released { get; } = [];

        public KeepAliveStatus Status { get; private set; } =
            KeepAliveStatus.Stopped(ForegroundServiceType.None);

#pragma warning disable CS0067 // The test double never raises the change event.
        public event EventHandler<KeepAliveStatusChangedEventArgs>? StatusChanged;
#pragma warning restore CS0067

        public Task<KeepAliveStatus> AcquireAsync(KeepAliveReason reason)
        {
            Acquired.Add(reason);
            Status = KeepAliveStatus.Active(Acquired, ForegroundServiceType.None);
            return Task.FromResult(Status);
        }

        public Task<KeepAliveStatus> ReleaseAsync(KeepAliveReason reason)
        {
            Released.Add(reason);
            Acquired.Remove(reason);
            Status = Acquired.Count == 0
                ? KeepAliveStatus.Stopped(ForegroundServiceType.None)
                : KeepAliveStatus.Active(Acquired, ForegroundServiceType.None);
            return Task.FromResult(Status);
        }
    }
}
