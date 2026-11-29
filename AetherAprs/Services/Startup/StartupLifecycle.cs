// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using Stateless;

namespace AetherAprs.Services.Startup;

/// <summary>
/// The lifecycle of the one startup run a process performs.
/// </summary>
public enum StartupLifecycleState
{
    /// <summary>No run has happened in this process yet.</summary>
    Idle,

    /// <summary>Steps are running; a later caller joins this run instead of starting another.</summary>
    Running,

    /// <summary>A run finished and its report is this process's startup result.</summary>
    Completed,

    /// <summary>
    /// The run stopped early because its token was signalled. It established nothing
    /// durable, so a later caller may start a fresh run.
    /// </summary>
    Cancelled,

    /// <summary>
    /// The run threw outside a step, so it produced no report. A later caller may
    /// start a fresh run.
    /// </summary>
    Failed
}

/// <summary>
/// The events that move the startup lifecycle.
/// </summary>
public enum StartupLifecycleTrigger
{
    /// <summary>A caller asks for the startup sequence.</summary>
    Start,

    /// <summary>The run produced a report that describes this process's startup.</summary>
    Complete,

    /// <summary>The run stopped early or produced nothing durable.</summary>
    Cancel,

    /// <summary>The run threw outside the step runner.</summary>
    Fail
}

/// <summary>
/// The startup lifecycle: which states exist, which transitions are legal, and which
/// states let a run start again.
/// </summary>
/// <remarks>
/// <para>
/// "Start once per process" used to be three separate null checks over a cached task
/// and a cached report. Declaring the rule here means a cancelled run is not mistaken
/// for a completed one by construction: only <see cref="StartupLifecycleState.Completed"/>
/// replays the previous report, and every other state admits a fresh
/// <see cref="StartupLifecycleTrigger.Start"/>.
/// </para>
/// <para>
/// The type is stateless: <see cref="Fire"/> takes the current state and returns the
/// next one. The owner stores the state next to the task it caches, so a long-lived
/// machine object would only duplicate it and invite the two copies to drift.
/// </para>
/// </remarks>
public static class StartupLifecycle
{
    /// <summary>Whether the sequence already ran to a conclusion this process keeps.</summary>
    public static bool HasCompleted(StartupLifecycleState state) =>
        state is StartupLifecycleState.Completed;

    /// <summary>Whether <paramref name="trigger"/> is legal from <paramref name="state"/>.</summary>
    public static bool CanFire(StartupLifecycleState state, StartupLifecycleTrigger trigger) =>
        CreateMachine(state).CanFire(trigger);

    /// <summary>
    /// Gets the triggers that are legal from <paramref name="state"/>.
    /// </summary>
    /// <param name="state">The state the run is in.</param>
    /// <returns>Every trigger the machine accepts from <paramref name="state"/>.</returns>
    public static IReadOnlyCollection<StartupLifecycleTrigger> PermittedTriggers(
        StartupLifecycleState state) =>
        [.. CreateMachine(state).PermittedTriggers];

    /// <summary>
    /// Applies <paramref name="trigger"/> to <paramref name="state"/>.
    /// </summary>
    /// <param name="state">The state the run is in.</param>
    /// <param name="trigger">The event being recorded.</param>
    /// <returns>The state the run moves to.</returns>
    /// <exception cref="InvalidOperationException">
    /// The trigger is not legal from <paramref name="state"/>. Callers that accept an
    /// out-of-order event must ask <see cref="CanFire"/> first.
    /// </exception>
    public static StartupLifecycleState Fire(
        StartupLifecycleState state,
        StartupLifecycleTrigger trigger)
    {
        StateMachine<StartupLifecycleState, StartupLifecycleTrigger> machine = CreateMachine(state);
        machine.Fire(trigger);
        return machine.State;
    }

    /// <summary>
    /// Applies <paramref name="trigger"/> when it is legal, and reports whether it was.
    /// </summary>
    /// <param name="state">The state the run is in.</param>
    /// <param name="trigger">The event being recorded.</param>
    /// <param name="next">The resulting state, or <paramref name="state"/> when the trigger is illegal.</param>
    /// <param name="onUnhandled">
    /// Receives the state and trigger of an illegal transition, so the owner can report
    /// it instead of silently dropping the event.
    /// </param>
    /// <returns><see langword="true"/> when the transition was applied.</returns>
    public static bool TryFire(
        StartupLifecycleState state,
        StartupLifecycleTrigger trigger,
        out StartupLifecycleState next,
        Action<StartupLifecycleState, StartupLifecycleTrigger>? onUnhandled = null)
    {
        StateMachine<StartupLifecycleState, StartupLifecycleTrigger> machine = CreateMachine(state);
        if (!machine.CanFire(trigger))
        {
            onUnhandled?.Invoke(state, trigger);
            next = state;
            return false;
        }

        machine.Fire(trigger);
        next = machine.State;
        return true;
    }

    /// <summary>
    /// Declares the transition table for one process. Building it per call keeps the
    /// type free of shared mutable state; a process performs one run, not one per
    /// inbound packet.
    /// </summary>
    private static StateMachine<StartupLifecycleState, StartupLifecycleTrigger> CreateMachine(
        StartupLifecycleState state)
    {
        StateMachine<StartupLifecycleState, StartupLifecycleTrigger> machine = new(state);

        // Nothing has run yet. This is the only state a process starts in.
        _ = machine.Configure(StartupLifecycleState.Idle)
            .Permit(StartupLifecycleTrigger.Start, StartupLifecycleState.Running);

        // A run is in flight. A second caller joins it rather than starting another,
        // and only the run itself decides how it ends.
        _ = machine.Configure(StartupLifecycleState.Running)
            .InternalTransition(StartupLifecycleTrigger.Start, () => { })
            .Permit(StartupLifecycleTrigger.Complete, StartupLifecycleState.Completed)
            .Permit(StartupLifecycleTrigger.Cancel, StartupLifecycleState.Cancelled)
            .Permit(StartupLifecycleTrigger.Fail, StartupLifecycleState.Failed);

        // The run decided this process's startup. Every later caller observes that
        // decision; re-running would arm or stop the session a second time.
        _ = machine.Configure(StartupLifecycleState.Completed)
            .InternalTransition(StartupLifecycleTrigger.Start, () => { });

        // A cancelled or failed run established nothing, so it does not satisfy
        // "start once per process": the next caller gets a fresh attempt.
        _ = machine.Configure(StartupLifecycleState.Cancelled)
            .Permit(StartupLifecycleTrigger.Start, StartupLifecycleState.Running);

        _ = machine.Configure(StartupLifecycleState.Failed)
            .Permit(StartupLifecycleTrigger.Start, StartupLifecycleState.Running);

        return machine;
    }
}
