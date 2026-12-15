// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Models;
using AetherAprs.Services.Lifecycle;
using AetherAprs.Services.Location;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AetherAprs.Tests.Services.Lifecycle;

public sealed class ApplicationSessionControlTests
{
    [Fact]
    public async Task StopAsync_DisarmsIntent_AndALateFaultCannotReconnect()
    {
        Guid portId = Guid.NewGuid();
        FakePortController controller = new() { BlockConnect = true };
        await using SessionCoordinator coordinator = CreateCoordinator(controller);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        await coordinator.StartAsync([portId], TestContext.Current.CancellationToken);
        await controller.ConnectStarted.Task;
        ApplicationSessionControl control = CreateControl(coordinator);

        ApplicationSessionStopResult result = await control.StopAsync();

        Assert.True(result.Succeeded);
        Assert.False(coordinator.Intent.IsArmed);
        Assert.Equal(SessionLifecycleState.Stopped, coordinator.State);
        Assert.Equal(1, controller.DisconnectAttempts);

        // A transport callback that was already in flight when the stop ran must
        // not reopen the session or move the lifecycle back to a running state.
        await coordinator.ReportPortFaultAsync(
            portId,
            new InvalidOperationException("late transport callback"),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, controller.ConnectAttempts);
        Assert.Equal(SessionLifecycleState.Stopped, coordinator.State);
        Assert.Equal(PortSessionState.Stopped, Assert.Single(coordinator.Ports).State);
    }

    [Fact]
    public async Task StopAsync_StopsEverySupervisedPort_EvenOneStartedByATransmit()
    {
        // Implicit transmit starts now go through the supervisor, so its disarm is
        // the whole running set: there is no second session outside its knowledge.
        Guid portId = Guid.NewGuid();
        FakePortController controller = new();
        await using SessionCoordinator coordinator = CreateCoordinator(controller);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        _ = await coordinator.StartPortAsync(portId, TestContext.Current.CancellationToken);
        Assert.Equal(PortSessionState.Connected, Assert.Single(coordinator.Ports).State);

        ApplicationSessionControl control = CreateControl(coordinator);

        ApplicationSessionStopResult result = await control.StopAsync();

        Assert.True(result.Succeeded);
        Assert.False(coordinator.Intent.IsArmed);
        Assert.Equal(PortSessionState.Stopped, Assert.Single(coordinator.Ports).State);
        Assert.Equal(1, controller.DisconnectAttempts);
    }

    [Fact]
    public async Task StopAsync_CancelsLocationWork_AndReleasesEveryKeepAliveReason()
    {
        FakeLocationTrackingService location = new();
        FakeKeepAliveService keepAlive = new();
        await using SessionCoordinator coordinator = CreateCoordinator(new FakePortController());
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        _ = await coordinator.StartPortAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);
        ApplicationSessionControl control = CreateControl(coordinator, location: location, keepAlive: keepAlive);

        ApplicationSessionStopResult result = await control.StopAsync();

        Assert.True(result.Succeeded);
        Assert.True(location.StopCalled);

        // Order is not part of the contract: the port hold is released by the
        // coordinator's state-change handler as soon as the session disarms, which
        // can be before the explicit location step runs. What matters is that both
        // reasons end up released.
        Assert.Contains(KeepAliveReason.LocationTracking, keepAlive.Released);
        Assert.Contains(KeepAliveReason.Ports, keepAlive.Released);
        Assert.Equal(2, keepAlive.Released.Count);
    }

    [Fact]
    public async Task StopAsync_ReportsAFailedPortStep_AndStillRunsTheRest()
    {
        FakeLocationTrackingService location = new();
        FakeKeepAliveService keepAlive = new();
        await using SessionCoordinator coordinator = CreateCoordinator(new ThrowingController());
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        _ = await coordinator.StartPortAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);
        ApplicationSessionControl control = CreateControl(
            coordinator,
            location: location,
            keepAlive: keepAlive);

        ApplicationSessionStopResult result = await control.StopAsync();

        Assert.False(result.Succeeded);
        ApplicationSessionStopFailure failure = Assert.Single(result.Failures);
        Assert.Equal("session", failure.Step);

        // The operator asked to close the application: one failed step must not
        // leave location polling or the foreground service running.
        Assert.True(location.StopCalled);
        Assert.Contains(KeepAliveReason.Ports, keepAlive.Released);
    }

    [Fact]
    public async Task StopAsync_SerializesConcurrentStops()
    {
        BlockingDisconnectController controller = new();
        await using SessionCoordinator coordinator = CreateCoordinator(controller);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        _ = await coordinator.StartPortAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);
        ApplicationSessionControl control = CreateControl(coordinator);

        Task<ApplicationSessionStopResult> first = control.StopAsync();
        await controller.DisconnectEntered.Task;
        Task<ApplicationSessionStopResult> second = control.StopAsync();

        controller.ReleaseDisconnect();

        await Task.WhenAll(first, second);

        // The stop gate keeps the two disconnects from interleaving, so the teardown
        // runs once and the second call reuses the already-stopped state.
        Assert.Equal(1, controller.MaxConcurrentDisconnects);
        Assert.Equal(0, controller.Failures);
    }

    [Fact]
    public async Task StopAsync_WhenNothingRuns_StillCompletesEveryStep()
    {
        await using SessionCoordinator coordinator = CreateCoordinator(new FakePortController());
        FakeLocationTrackingService location = new();
        FakeKeepAliveService keepAlive = new();
        ApplicationSessionControl control = CreateControl(coordinator, location: location, keepAlive: keepAlive);

        ApplicationSessionStopResult result = await control.StopAsync();

        Assert.True(result.Succeeded);
        Assert.False(coordinator.Intent.IsArmed);
        Assert.True(location.StopCalled);

        // The port reason is derived from the session intent, so a disarmed session
        // never held it: the coordinator skips the release instead of asking the
        // platform to clear a reason nobody acquired.
        Assert.Equal([KeepAliveReason.LocationTracking], keepAlive.Released);
    }

    private static ApplicationSessionControl CreateControl(
        SessionCoordinator coordinator,
        FakeLocationTrackingService? location = null,
        FakeKeepAliveService? keepAlive = null)
    {
        FakeKeepAliveService keepAliveService = keepAlive ?? new FakeKeepAliveService();
        PortKeepAliveCoordinator portKeepAlive = new(
            coordinator,
            keepAliveService,
            NullLogger<PortKeepAliveCoordinator>.Instance);

        // Reflect the session the test already armed, which is what the startup
        // phase does once it has armed the intent.
        portKeepAlive.SyncAsync().GetAwaiter().GetResult();

        return new(
            coordinator,
            new LocationCoordinator(
                location ?? new FakeLocationTrackingService(),
                TimeProvider.System,
                NullLogger<LocationCoordinator>.Instance),
            keepAliveService,
            portKeepAlive,
            NullLogger<ApplicationSessionControl>.Instance);
    }

    private static SessionCoordinator CreateCoordinator(ISessionPortController controller) =>
        new(
            controller,
            new RecordingStateStore(),
            delayAsync: (_, _) => Task.CompletedTask,
            jitter: () => 0,
            initialBackoff: TimeSpan.FromSeconds(1),
            maximumBackoff: TimeSpan.FromSeconds(2),
            diagnosticPersistInterval: TimeSpan.Zero);

    private sealed class FakePortController : ISessionPortController
    {
        public bool BlockConnect { get; set; }
        public int ConnectAttempts { get; private set; }
        public int DisconnectAttempts { get; private set; }
        public TaskCompletionSource ConnectStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsLive(Guid portId) => true;

        public async Task ConnectAsync(Guid portId, int attempt, CancellationToken cancellationToken)
        {
            ConnectAttempts++;
            ConnectStarted.TrySetResult();

            if (BlockConnect)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }
        }

        public Task DisconnectAsync(Guid portId, CancellationToken cancellationToken)
        {
            DisconnectAttempts++;
            return Task.CompletedTask;
        }

        public Task ForgetAsync(Guid portId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    /// <summary>
    /// Connects but refuses to disconnect, so the teardown has a failing step that
    /// the rest of the stop must survive.
    /// </summary>
    private sealed class ThrowingController : ISessionPortController
    {
        public Task ConnectAsync(Guid portId, int attempt, CancellationToken cancellationToken) => Task.CompletedTask;

        public bool IsLive(Guid portId) => true;

        public Task DisconnectAsync(Guid portId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("simulated disconnect failure");

        public Task ForgetAsync(Guid portId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    /// <summary>
    /// Holds the disconnect open so two stops can be observed for serialization.
    /// </summary>
    private sealed class BlockingDisconnectController : ISessionPortController
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _activeDisconnects;

        public int MaxConcurrentDisconnects { get; private set; }

        public int Failures { get; private set; }

        public TaskCompletionSource DisconnectEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseDisconnect() => _gate.TrySetResult();

        public Task ConnectAsync(Guid portId, int attempt, CancellationToken cancellationToken) => Task.CompletedTask;

        public bool IsLive(Guid portId) => true;

        public async Task DisconnectAsync(Guid portId, CancellationToken cancellationToken)
        {
            int active = Interlocked.Increment(ref _activeDisconnects);
            MaxConcurrentDisconnects = Math.Max(MaxConcurrentDisconnects, active);
            DisconnectEntered.TrySetResult();

            try
            {
                await _gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Failures++;
                throw;
            }
            finally
            {
                Interlocked.Decrement(ref _activeDisconnects);
            }
        }

        public Task ForgetAsync(Guid portId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class RecordingStateStore : ISessionStateStore
    {
        public Task<SessionSnapshot?> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<SessionSnapshot?>(null);

        public Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class FakeLocationTrackingService : ILocationTrackingService
    {
        public bool StopCalled { get; private set; }

        public LocationData? CurrentLocation => null;
        public bool IsTracking => false;
        public bool IsLocationAvailable => false;

        public event EventHandler<LocationData>? LocationUpdated
        {
            add { }
            remove { }
        }

        public Task<LocationTrackingStart> StartTrackingAsync() =>
            Task.FromResult(LocationTrackingStart.Unavailable);

        public static Task<LocationTrackingStart> RequestPermissionAndStartTrackingAsync() =>
            Task.FromResult(LocationTrackingStart.Unavailable);

        public void StopTracking() => StopCalled = true;

        public void Dispose()
        {
        }
    }

    private sealed class FakeKeepAliveService : IKeepAliveService
    {
        public List<KeepAliveReason> Released { get; } = [];

        public KeepAliveStatus Status { get; private set; } = KeepAliveStatus.Stopped(ForegroundServiceType.None);

        public event EventHandler<KeepAliveStatusChangedEventArgs>? StatusChanged
        {
            add { }
            remove { }
        }

        public Task<KeepAliveStatus> AcquireAsync(KeepAliveReason reason) => Task.FromResult(Status);

        public Task<KeepAliveStatus> ReleaseAsync(KeepAliveReason reason)
        {
            Released.Add(reason);
            return Task.FromResult(Status);
        }
    }
}
