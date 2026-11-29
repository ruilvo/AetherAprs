// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Startup;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AetherAprs.Tests.Services.Startup;

public sealed class StartupLifecycleTests
{
    [Fact]
    public void PermittedTriggers_FromIdle_IsOnlyStart()
    {
        IReadOnlyCollection<StartupLifecycleTrigger> triggers =
            StartupLifecycle.PermittedTriggers(StartupLifecycleState.Idle);

        Assert.Equal(new[] { StartupLifecycleTrigger.Start }, triggers);
    }

    [Fact]
    public void PermittedTriggers_WhileRunning_AreEveryOutcomeAndJoin()
    {
        IReadOnlyCollection<StartupLifecycleTrigger> triggers =
            StartupLifecycle.PermittedTriggers(StartupLifecycleState.Running);

        Assert.Equal(
            new[]
            {
                StartupLifecycleTrigger.Start,
                StartupLifecycleTrigger.Complete,
                StartupLifecycleTrigger.Cancel,
                StartupLifecycleTrigger.Fail
            },
            triggers.OrderBy(trigger => trigger).ToArray());
    }

    [Fact]
    public void PermittedTriggers_WhenCompleted_IsOnlyStart()
    {
        IReadOnlyCollection<StartupLifecycleTrigger> triggers =
            StartupLifecycle.PermittedTriggers(StartupLifecycleState.Completed);

        Assert.Equal(new[] { StartupLifecycleTrigger.Start }, triggers);
    }

    [Fact]
    public void Fire_StartFromIdle_MovesToRunning()
    {
        Assert.Equal(
            StartupLifecycleState.Running,
            StartupLifecycle.Fire(StartupLifecycleState.Idle, StartupLifecycleTrigger.Start));
    }

    [Fact]
    public void Fire_StartWhileRunning_StaysRunning()
    {
        Assert.Equal(
            StartupLifecycleState.Running,
            StartupLifecycle.Fire(StartupLifecycleState.Running, StartupLifecycleTrigger.Start));
    }

    [Fact]
    public void Fire_StartWhenCompleted_StaysCompleted()
    {
        Assert.Equal(
            StartupLifecycleState.Completed,
            StartupLifecycle.Fire(StartupLifecycleState.Completed, StartupLifecycleTrigger.Start));
    }

    [Theory]
    [InlineData(StartupLifecycleTrigger.Complete, StartupLifecycleState.Completed)]
    [InlineData(StartupLifecycleTrigger.Cancel, StartupLifecycleState.Cancelled)]
    [InlineData(StartupLifecycleTrigger.Fail, StartupLifecycleState.Failed)]
    public void Fire_OutcomeFromRunning_ReachesTheReportedState(
        StartupLifecycleTrigger trigger,
        StartupLifecycleState expected)
    {
        Assert.Equal(
            expected,
            StartupLifecycle.Fire(StartupLifecycleState.Running, trigger));
    }

    [Theory]
    [InlineData(StartupLifecycleState.Cancelled)]
    [InlineData(StartupLifecycleState.Failed)]
    public void Fire_StartAfterAnInconclusiveRun_StartsAgain(StartupLifecycleState state)
    {
        Assert.Equal(
            StartupLifecycleState.Running,
            StartupLifecycle.Fire(state, StartupLifecycleTrigger.Start));
    }

    [Fact]
    public void Fire_CompleteWhenIdle_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StartupLifecycle.Fire(StartupLifecycleState.Idle, StartupLifecycleTrigger.Complete));
    }

    [Fact]
    public void TryFire_IllegalTrigger_KeepsTheStateAndReportsIt()
    {
        List<(StartupLifecycleState State, StartupLifecycleTrigger Trigger)> reported = [];

        bool applied = StartupLifecycle.TryFire(
            StartupLifecycleState.Completed,
            StartupLifecycleTrigger.Complete,
            out StartupLifecycleState next,
            (state, trigger) => reported.Add((state, trigger)));

        Assert.False(applied);
        Assert.Equal(StartupLifecycleState.Completed, next);
        Assert.Equal((StartupLifecycleState.Completed, StartupLifecycleTrigger.Complete), reported[0]);
    }

    [Fact]
    public void TryFire_LegalTrigger_DoesNotReportAndReturnsTheNextState()
    {
        bool reported = false;

        bool applied = StartupLifecycle.TryFire(
            StartupLifecycleState.Running,
            StartupLifecycleTrigger.Complete,
            out StartupLifecycleState next,
            (_, _) => reported = true);

        Assert.True(applied);
        Assert.False(reported);
        Assert.Equal(StartupLifecycleState.Completed, next);
    }

    [Fact]
    public void HasCompleted_IsTrueOnlyForTheFinishedRun()
    {
        Assert.True(StartupLifecycle.HasCompleted(StartupLifecycleState.Completed));
        Assert.False(StartupLifecycle.HasCompleted(StartupLifecycleState.Idle));
        Assert.False(StartupLifecycle.HasCompleted(StartupLifecycleState.Running));
        Assert.False(StartupLifecycle.HasCompleted(StartupLifecycleState.Cancelled));
        Assert.False(StartupLifecycle.HasCompleted(StartupLifecycleState.Failed));
    }

    [Fact]
    public async Task ApplicationStartup_CancelledRun_DoesNotCountAndTheNextCallRunsAgain()
    {
        int attempts = 0;
        using CancellationTokenSource cancellation = new();
        ApplicationStartup startup = new(
            [
                new StartupStep("sessions", async token =>
                {
                    if (Interlocked.Increment(ref attempts) == 1)
                    {
                        await cancellation.CancelAsync().ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                    }
                })
            ],
            NullLogger<ApplicationStartup>.Instance);

        StartupReport cancelled = await startup.RunAsync(cancellation.Token);

        Assert.True(cancelled.WasCancelled);
        Assert.False(startup.HasRun);
        Assert.Null(startup.LastReport);

        StartupReport second = await startup.RunAsync(TestContext.Current.CancellationToken);

        Assert.False(second.WasCancelled);
        Assert.True(second.Succeeded);
        Assert.True(startup.HasRun);
        Assert.Same(second, startup.LastReport);
        Assert.Equal(2, attempts);
    }
}
