// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Tests.Helpers;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Seams;

/// <summary>
/// Invariant: a transport fault releases the running session before anyone is told
/// the port faulted, so the coordinator and the session manager never both claim a
/// dead port is live.
/// </summary>
public sealed class PortSessionSeamTests
{
    [Fact]
    public async Task TransportFault_ReleasesTheSessionBeforeRaisingTheEvent()
    {
        Guid portId = Guid.NewGuid();
        PortConfig port = CreateKissPort(portId);
        using TempAppDatabase db = TempAppDatabase.Create(port);
        ScriptedPortModem modem = new();
        await using PortSessionManager manager = TestSessionManager.Create(
            new FirstThenFailingModemFactory(modem));
        await using TestPortService.PortRuntime runtime = CreateRuntime(db, manager);
        await runtime.Service.InitializeAsync(TestContext.Current.CancellationToken);

        await runtime.Service.SetPortEnabledAsync(portId, true);
        Assert.True(manager.IsRunning(portId));

        // The event runs synchronously inside the modem callback, so recording the
        // answer here proves the ordering. Assert outside the handler: the manager
        // swallows subscriber exceptions on purpose, which would hide a failed assert.
        bool runningDuringFault = true;
        TaskCompletionSource<bool> faultRaised = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.Telemetry.TransportFaulted += (_, _) =>
        {
            runningDuringFault = manager.IsRunning(portId);
            faultRaised.TrySetResult(true);
        };

        modem.RaiseReceiveError(new IOException("socket lost"));

        await faultRaised.Task.WaitAsync(
            TestTimeouts.TestTimeout,
            TestContext.Current.CancellationToken);

        Assert.False(runningDuringFault);
        Assert.False(manager.IsRunning(portId));
    }

    [Fact]
    public async Task TransportFault_CoordinatorAndManagerAgreeThePortIsDown()
    {
        Guid portId = Guid.NewGuid();
        PortConfig port = CreateKissPort(portId);
        using TempAppDatabase db = TempAppDatabase.Create(port);
        ScriptedPortModem modem = new();
        await using PortSessionManager manager = TestSessionManager.Create(
            new FirstThenFailingModemFactory(modem));

        IPortConfigurationSource configuration = Substitute.For<IPortConfigurationSource>();
        configuration.Find(portId).Returns(port);
        PortSessionController controller = new(configuration, manager);

        // The supervisor's first reconnect fails, then parks on this delay. Parking
        // makes the Degraded state observable instead of racing a real backoff timer.
        TaskCompletionSource reconnectParked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            _ = delay;
            reconnectParked.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }

        await using SessionCoordinator coordinator = new(
            controller,
            StoreFactory.CreateSessionStateStore(db),
            delayAsync: DelayAsync,
            diagnosticPersistInterval: TimeSpan.Zero);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        PortSessionStatus started = await coordinator.StartPortAsync(
            portId,
            TestContext.Current.CancellationToken);
        Assert.Equal(PortSessionState.Connected, started.State);
        Assert.True(manager.IsRunning(portId));

        IOException fault = new("socket lost");
        modem.RaiseReceiveError(fault);
        await coordinator.ReportPortFaultAsync(
            portId,
            fault,
            TestContext.Current.CancellationToken);

        await reconnectParked.Task.WaitAsync(
            TestTimeouts.TestTimeout,
            TestContext.Current.CancellationToken);

        PortSessionStatus? settled = coordinator.FindStatus(portId);
        Assert.NotNull(settled);
        Assert.Equal(PortSessionState.Degraded, settled.State);
        Assert.Equal(settled.State == PortSessionState.Connected, manager.IsRunning(portId));
    }

    [Fact]
    public async Task ConnectOnce_ReportsTheObservedStateNotAnAssumption()
    {
        Guid portId = Guid.NewGuid();

        // A modem whose Start does nothing: ConnectAsync returns, but no session is
        // live. The coordinator must report that fact, not assume Connected.
        ScriptedPortController controller = new() { Live = false };

        await using SessionCoordinator coordinator = new(
            controller,
            new InMemoryStateStore(),
            delayAsync: (_, _) => Task.CompletedTask,
            diagnosticPersistInterval: TimeSpan.Zero);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        PortSessionStatus status = await coordinator.ConnectOnceAsync(
            portId,
            TestContext.Current.CancellationToken);

        PortSessionStatus? observed = coordinator.FindStatus(portId);
        Assert.NotNull(observed);
        Assert.Equal(PortSessionState.Degraded, observed.State);
        Assert.Equal(observed, status);
    }

    [Fact]
    public async Task Reconnect_ReportsConnectedOnlyWhenTheManagerIsLive()
    {
        Guid portId = Guid.NewGuid();
        ScriptedPortController controller = new() { Live = true };

        TaskCompletionSource reconnectParked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            _ = delay;
            reconnectParked.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }

        await using SessionCoordinator coordinator = new(
            controller,
            new InMemoryStateStore(),
            delayAsync: DelayAsync,
            diagnosticPersistInterval: TimeSpan.Zero);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        PortSessionStatus started = await coordinator.StartPortAsync(
            portId,
            TestContext.Current.CancellationToken);
        Assert.Equal(PortSessionState.Connected, started.State);

        // The transport faulted, so the manager no longer holds a live session. The
        // reconnect attempt returns from ConnectAsync without a live session and must
        // never be reported as Connected.
        controller.Live = false;
        await coordinator.ReportPortFaultAsync(
            portId,
            new IOException("socket lost"),
            TestContext.Current.CancellationToken);

        await reconnectParked.Task.WaitAsync(
            TestTimeouts.TestTimeout,
            TestContext.Current.CancellationToken);

        PortSessionStatus? settled = coordinator.FindStatus(portId);
        Assert.NotNull(settled);
        Assert.Equal(PortSessionState.Degraded, settled.State);
        Assert.NotEqual(PortSessionState.Connected, settled.State);
        Assert.Equal(2, controller.ConnectAttempts);

        // A transport fault ends the session, so the next supervision run starts a
        // fresh sequence: the reconnect is attempt one, not a continuation of the
        // dead session's count.
        Assert.Equal([1, 1], controller.Attempts);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("fault")]
    [InlineData("reconnect")]
    [InlineData("cancel")]
    [InlineData("dispose")]
    public async Task EveryTransition_LeavesBothOwnersConsistent(string transition)
    {
        Guid portId = Guid.NewGuid();
        PortConfig port = CreateKissPort(portId);
        using TempAppDatabase db = TempAppDatabase.Create(port);

        ScriptedPortModem first = new();
        ScriptedPortModem second = new();
        bool reconnectSucceeds = transition is "reconnect";
        await using PortSessionManager manager = TestSessionManager.Create(
            new ReconnectingModemFactory(first, second, reconnectSucceeds));

        IPortConfigurationSource configuration = Substitute.For<IPortConfigurationSource>();
        configuration.Find(portId).Returns(port);
        PortSessionController controller = new(configuration, manager);

        bool parkReconnects = transition is "fault" or "cancel";
        TaskCompletionSource reconnectParked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            _ = delay;
            reconnectParked.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }

        await using SessionCoordinator coordinator = new(
            controller,
            StoreFactory.CreateSessionStateStore(db),
            delayAsync: parkReconnects
                ? DelayAsync
                : (_, _) => Task.CompletedTask,
            diagnosticPersistInterval: TimeSpan.Zero);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        PortSessionStatus started = await coordinator.StartPortAsync(
            portId,
            TestContext.Current.CancellationToken);
        Assert.Equal(PortSessionState.Connected, started.State);
        AssertAgreement(coordinator, manager, portId);

        switch (transition)
        {
            case "start":
                break;

            case "stop":
                await coordinator.StopPortAsync(portId, TestContext.Current.CancellationToken);
                break;

            case "fault":
                await RaiseFaultAsync(first, portId, coordinator);
                await reconnectParked.Task.WaitAsync(
                    TestTimeouts.TestTimeout,
                    TestContext.Current.CancellationToken);
                break;

            case "reconnect":
                await RaiseFaultAsync(first, portId, coordinator);
                await WaitForAsync(() =>
                    manager.GetLiveness(portId) is PortSessionLiveness.Live &&
                    coordinator.FindStatus(portId) is { State: PortSessionState.Connected });
                break;

            case "cancel":
                await RaiseFaultAsync(first, portId, coordinator);
                await reconnectParked.Task.WaitAsync(
                    TestTimeouts.TestTimeout,
                    TestContext.Current.CancellationToken);
                await coordinator.StopAllPortsAsync(TestContext.Current.CancellationToken);
                break;

            case "dispose":
                await coordinator.DisposeAsync();
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(transition));
        }

        AssertAgreement(coordinator, manager, portId);
    }

    private static async Task RaiseFaultAsync(
        ScriptedPortModem modem,
        Guid portId,
        SessionCoordinator coordinator)
    {
        IOException fault = new("socket lost");
        modem.RaiseReceiveError(fault);
        await coordinator
            .ReportPortFaultAsync(portId, fault, TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
    }

    private static void AssertAgreement(
        SessionCoordinator coordinator,
        IPortSessionManager manager,
        Guid portId)
    {
        PortSessionStatus status = Assert.IsType<PortSessionStatus>(coordinator.FindStatus(portId));
        PortSessionLiveness liveness = manager.GetLiveness(portId);

        // The only liveness fact is the manager's. The coordinator's state is a
        // projection of that fact, never an independent opinion.
        Assert.Equal(liveness is PortSessionLiveness.Live, status.State is PortSessionState.Connected);
        Assert.Equal(liveness is PortSessionLiveness.Live, manager.IsRunning(portId));
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition(), "The expected session state did not settle.");
    }

    private static TestPortService.PortRuntime CreateRuntime(
        TempAppDatabase db,
        IPortSessionManager manager)
    {
        IDigipeaterService digipeater = Substitute.For<IDigipeaterService>();
        digipeater.GetDigipeatTargets(
            Arg.Any<AprsPacket>(),
            Arg.Any<Guid>(),
            Arg.Any<bool>(),
            Arg.Any<IReadOnlyList<PortInfo>>())
            .Returns([]);

        return TestPortService.CreateRuntime(
            db,
            manager,
            new TestPortService.PortServiceCollaborators
            {
                PacketStorageService = Substitute.For<IPacketStorageService>(),
                DigipeaterService = digipeater,
                KeepAliveService = Substitute.For<IKeepAliveService>()
            });
    }

    private static PortConfig CreateKissPort(Guid portId) => new()
    {
        Id = portId,
        Name = "Seam",
        IsEnabled = false,
        IsRx = true,
        IsTx = true,
        TypeSettings = new KissSettings
        {
            Transport = new TcpKissTransportSettings { Host = "127.0.0.1", Port = 8001 }
        }
    };

    /// <summary>
    /// Opens a modem once, then fails every later attempt, so a reconnect after a
    /// fault cannot silently reuse the dead transport.
    /// </summary>
    private sealed class FirstThenFailingModemFactory(IPortModem modem) : IModemFactory
    {
        private int _created;

        public Task<IPortModem> CreateAsync(
            PortConfig port,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Interlocked.Increment(ref _created) == 1)
            {
                return Task.FromResult(modem);
            }

            throw new IOException("The transport is gone.");
        }
    }

    /// <summary>
    /// Opens a modem once, then either fails every later attempt or opens a second
    /// modem, depending on the transition under test.
    /// </summary>
    private sealed class ReconnectingModemFactory(
        IPortModem first,
        IPortModem second,
        bool reconnectSucceeds) : IModemFactory
    {
        private int _created;

        public Task<IPortModem> CreateAsync(
            PortConfig port,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Interlocked.Increment(ref _created) == 1)
            {
                return Task.FromResult(first);
            }

            return reconnectSucceeds
                ? Task.FromResult(second)
                : throw new IOException("The transport is gone.");
        }
    }

    private sealed class ScriptedPortModem : IPortModem
    {
        public string TransportName => "Scripted";

        public event EventHandler<AprsPacket>? PacketReceived;

        public event EventHandler<Exception>? ReceiveError;

        public void Start()
        {
        }

        public Task StopAsync() => Task.CompletedTask;

        public Task SendAsync(AprsPacket packet, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void RaiseReceiveError(Exception exception) => ReceiveError?.Invoke(this, exception);

        public void RaisePacketReceived(AprsPacket packet) => PacketReceived?.Invoke(this, packet);
    }

    /// <summary>
    /// The coordinator's collaborator with the mechanism behind it; <see cref="Live"/>
    /// is the fact the real manager would report.
    /// </summary>
    private sealed class ScriptedPortController : ISessionPortController
    {
        public bool Live { get; set; }

        public int ConnectAttempts { get; private set; }

        public List<int> Attempts { get; } = [];

        public Task ConnectAsync(Guid portId, int attempt, CancellationToken cancellationToken)
        {
            ConnectAttempts++;
            Attempts.Add(attempt);
            return Task.CompletedTask;
        }

        public bool IsLive(Guid portId) => Live;

        public Task DisconnectAsync(Guid portId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task ForgetAsync(Guid portId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class InMemoryStateStore : ISessionStateStore
    {
        public Task<SessionSnapshot?> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<SessionSnapshot?>(null);

        public Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
