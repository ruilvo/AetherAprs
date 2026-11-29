// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Diagnostics;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Startup;

/// <summary>
/// Runs startup steps in declaration order and reports what happened.
/// </summary>
/// <remarks>
/// <para>
/// The sequence is deliberately stored as one ordered list instead of scattered
/// fire-and-forget tasks: the operator sees one deterministic order, a failure is
/// attributed to the step that caused it, and a required failure stops the run
/// instead of letting half the application start.
/// </para>
/// <para>
/// Which run happens and which report the process keeps is decided by
/// <see cref="StartupLifecycle"/>; this type only performs the steps and stores the
/// outcome the lifecycle names. Every transition happens under <see cref="_runLock"/>,
/// so the machine and the cached task can never disagree about whether a run is in
/// flight.
/// </para>
/// </remarks>
public sealed class ApplicationStartup : IApplicationStartup
{
    private readonly StartupStep[] _steps;
    private readonly ILogger<ApplicationStartup> _logger;
    private readonly IDiagnosticEventSink? _diagnostics;
    private readonly Lock _runLock = new();
    private TaskCompletionSource<StartupReport>? _run;
    private StartupReport? _report;
    private StartupLifecycleState _lifecycle = StartupLifecycleState.Idle;

    /// <summary>
    /// Initializes a new startup runner.
    /// </summary>
    /// <param name="steps">The steps, in the order they must run.</param>
    /// <param name="logger">The logger for step outcomes.</param>
    /// <param name="diagnostics">An optional sink for the support report.</param>
    public ApplicationStartup(
        IEnumerable<StartupStep> steps,
        ILogger<ApplicationStartup> logger,
        IDiagnosticEventSink? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(logger);

        _steps = [.. steps];
        _logger = logger;
        _diagnostics = diagnostics;
    }

    /// <inheritdoc />
    public event EventHandler<StartupStepCompletedEventArgs>? StepCompleted;

    /// <inheritdoc />
    /// <remarks>
    /// The report is written once, in the same critical section that moves the
    /// lifecycle to <see cref="StartupLifecycleState.Completed"/>, so a non-null report
    /// and a completed lifecycle are the same fact.
    /// </remarks>
    public bool HasRun => Volatile.Read(ref _report) is not null;

    /// <inheritdoc />
    public StartupReport? LastReport => Volatile.Read(ref _report);

    /// <inheritdoc />
    public async Task<StartupReport> RunAsync(CancellationToken cancellationToken = default)
    {
        // A caller that is already cancelled asks for nothing: registering a run and
        // clearing it again left a window where a concurrent caller joined a run that
        // no one was driving. The caller still receives a report, so the skipped
        // sequence is visible instead of surfacing as a throw.
        if (cancellationToken.IsCancellationRequested)
        {
            return BuildSkippedReport();
        }

        TaskCompletionSource<StartupReport> run;
        bool drives;

        // Concurrent callers share the one run: a second activity creation must
        // observe the first run's outcome instead of arming or stopping again. Only
        // the caller that created the ticket drives the steps; a caller that merely
        // joined the run waits for the outcome.
        lock (_runLock)
        {
            if (StartupLifecycle.HasCompleted(_lifecycle))
            {
                // The finished run decided this process's startup; a later caller
                // replays that decision instead of arming or stopping again.
                return _report!;
            }

            drives = _run is null;
            if (drives)
            {
                _run = new TaskCompletionSource<StartupReport>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }

            run = _run!;
            TransitionLocked(StartupLifecycleTrigger.Start);
        }

        if (drives)
        {
            _ = DriveAsync(run, cancellationToken);
        }

        return await run.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Applies a lifecycle trigger. Callers must hold <see cref="_runLock"/>.
    /// </summary>
    private void TransitionLocked(StartupLifecycleTrigger trigger)
    {
        _ = StartupLifecycle.TryFire(
            _lifecycle,
            trigger,
            out StartupLifecycleState next,
            ReportIllegalTransition);
        _lifecycle = next;
    }

    /// <summary>
    /// Reports a lifecycle event that the table refuses, so an out-of-order transition
    /// is visible in diagnostics instead of being dropped.
    /// </summary>
    private void ReportIllegalTransition(
        StartupLifecycleState state,
        StartupLifecycleTrigger trigger)
    {
        string reason = $"The startup lifecycle ignored {trigger} while it was {state}.";
        _logger.LogWarning("{Reason}", reason);
        _diagnostics?.Record("startup", DiagnosticSeverity.Warning, "IgnoredTransition", reason);
    }

    /// <summary>
    /// Describes a run that never started because its caller was already cancelled.
    /// </summary>
    private StartupReport BuildSkippedReport()
    {
        List<StartupStepResult> results = [with(_steps.Length)];
        foreach (StartupStep step in _steps)
        {
            results.Add(new StartupStepResult(step.Name, StartupStepOutcome.Skipped, TimeSpan.Zero, null));
        }

        return new StartupReport(results, wasCancelled: true);
    }

    private async Task DriveAsync(
        TaskCompletionSource<StartupReport> run,
        CancellationToken cancellationToken)
    {
        StartupReport? report = null;
        Exception? failure = null;

        try
        {
            report = await RunStepsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            failure = exception;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        lock (_runLock)
        {
            if (ReferenceEquals(_run, run))
            {
                _run = null;

                // The lifecycle decides whether this run counts. A run that stopped
                // early, or threw outside the step runner, established nothing and must
                // not stay cached: the operator can start again (a process restart, a
                // resumed activity) and needs a fresh attempt.
                if (failure is OperationCanceledException || report is { WasCancelled: true })
                {
                    TransitionLocked(StartupLifecycleTrigger.Cancel);
                }
                else if (failure is not null)
                {
                    TransitionLocked(StartupLifecycleTrigger.Fail);
                }
                else
                {
                    Volatile.Write(ref _report, report);
                    TransitionLocked(StartupLifecycleTrigger.Complete);
                }
            }
        }

        if (failure is OperationCanceledException cancellation)
        {
            run.TrySetCanceled(cancellation.CancellationToken);
        }
        else if (failure is not null)
        {
            run.TrySetException(failure);
        }
        else
        {
            run.TrySetResult(report!);
        }
    }

    private async Task<StartupReport> RunStepsAsync(CancellationToken cancellationToken)
    {
        List<StartupStepResult> results = [with(_steps.Length)];
        bool cancelled = false;
        bool stopped = false;

        foreach (StartupStep step in _steps)
        {
            if (stopped || cancellationToken.IsCancellationRequested)
            {
                cancelled |= cancellationToken.IsCancellationRequested;
                results.Add(new StartupStepResult(step.Name, StartupStepOutcome.Skipped, TimeSpan.Zero, null));
                continue;
            }

            long startedAt = Stopwatch.GetTimestamp();
            StartupStepResult result;

            try
            {
                await step.RunAsync(cancellationToken).ConfigureAwait(false);
                result = new StartupStepResult(
                    step.Name,
                    StartupStepOutcome.Completed,
                    Stopwatch.GetElapsedTime(startedAt),
                    null);

                _logger.LogInformation("Startup step {Step} completed.", step.Name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                stopped = true;
                result = new StartupStepResult(
                    step.Name,
                    StartupStepOutcome.Skipped,
                    Stopwatch.GetElapsedTime(startedAt),
                    null);
            }
            catch (Exception exception)
            {
                result = new StartupStepResult(
                    step.Name,
                    StartupStepOutcome.Failed,
                    Stopwatch.GetElapsedTime(startedAt),
                    exception);

                _logger.LogError(exception, "Startup step {Step} failed.", step.Name);
                _diagnostics?.Record(
                    "startup",
                    DiagnosticSeverity.Error,
                    "Failed",
                    $"The {step.Name} startup step failed.",
                    step.Name);

                // An optional step is a feature the operator can live without for
                // this launch; a required step failing means the rest is unsafe.
                stopped = step.IsRequired;
            }

            results.Add(result);
            RaiseStepCompleted(result);
        }

        StartupReport report = new(results, cancelled);

        // Recording the report as this process's startup result is the lifecycle's
        // decision, not the step runner's: a cancelled run must leave HasRun and
        // LastReport clear so the next caller starts a fresh attempt.
        if (report.Succeeded)
        {
            _logger.LogInformation("Application startup completed.");
        }
        else if (report.WasCancelled)
        {
            _logger.LogInformation("Application startup was cancelled before every step ran.");
        }
        else
        {
            _logger.LogWarning("Application startup did not complete.");
        }

        return report;
    }

    private void RaiseStepCompleted(StartupStepResult result)
    {
        EventHandler<StartupStepCompletedEventArgs>? handler = StepCompleted;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new StartupStepCompletedEventArgs { Result = result });
        }
        catch (Exception exception)
        {
            // An observer must not turn a finished step into a failed one.
            _logger.LogError(exception, "A startup step observer failed for {Step}.", result.Name);
        }
    }
}
