<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0031: Session liveness has one owner

## Status

Accepted — 2026-12-02

## Context

A port session has two collaborators. `PortSessionManager` owns the modem: its slot dictionary is the only
place an `ActiveSession` exists, and its per-slot `SemaphoreSlim` is the only thing that serializes a start
against a stop. `SessionCoordinator` owns intent and policy: which ports the operator asked to run, the
backoff, and the status row the UI reads.

Before this decision, both collaborators also claimed to know whether a port was live. The manager exposed
`IsRunning`, `RunningPortIds`, and the raw `Session`/`Closing` fields; the coordinator kept `_supervisions`,
a second per-port registry with its own loop and token source, plus `_gate` around its status dictionary.
`_supervisions` existed to prevent two reconnect loops for one port, which duplicated the manager's slot
gate. The two gates could disagree: the coordinator could believe a loop was running while the manager had
already released the session, or the reverse.

The attempt number was counted twice. The manager derived it from `SessionSlot.FailedAttempts + 1` and reset
that counter on success and on stop; the coordinator maintained its own `retryCount`. A connector therefore
reported progress against a sequence the coordinator did not necessarily own, and a stop could reset a
number the next supervision run still expected to continue.

Two stop sweeps existed with the same result type. `PortSessionManager.StopAllAsync` and
`SessionCoordinator.StopCoreAsync` both walked the ports and both produced `PortSessionStopResult`, so the
caller had to know which one was authoritative. Two projections, `RunningPortIds` and `TrackedPortCount`,
had no production reader at all.

Finally, the manager's liveness vocabulary was incomplete. `StopCoreAsync` cleared `Session` before it began
waiting for outstanding sends and tearing the modem down, so a reader could only see `NotRunning` for the
whole teardown. There was no way to say "this port is stopping, do not start it again yet".

## Decision

**The manager writes liveness; the coordinator is told it. The coordinator never derives a second answer.**

1. `IPortSessionManager.GetLiveness(Guid)` returns `PortSessionLiveness`: `NotRunning`, `Live`, or
   `Stopping`. `IsRunning` is the predicate `GetLiveness == Live`. `Stopping` is observable because a stop
   sets `Closing` while the session remains installed and clears `Session` only in the `finally` after the
   drain and teardown. `SendAsync` refuses new sends for the whole `Closing` window.
2. The manager's per-slot gate is the only serialization point for a connect attempt. It covers the factory,
   the modem start, and the session install. The coordinator does not gate connects and does not hold a
   second per-port mutex.
3. The coordinator owns the only retry count. `ISessionPortController.ConnectAsync(Guid, int attempt,
   CancellationToken)` and `IPortSessionManager.StartAsync(PortConfig, int attempt, CancellationToken)`
   forward it to `KissConnectionContext`; the manager has no counter and resets nothing. A transport fault
   ends the session, so the next supervision run starts at attempt one.
4. `SessionCoordinator.StopCoreAsync` is the only stop sweep. It calls `StopAsync` per port and is the only
   producer of `PortSessionStopResult` for a sweep. `PortSessionManager.StopAllAsync` is deleted. The
   manager still stops its own slots inside `DisposeAsync`, because disposing the manager is its own
   teardown, not a second public sweep.
5. The coordinator keeps one `PortLoop` handle per port. The handle owns the retry loop's token source and
   completion so stop and dispose can cancel and await it. It is not a gate and does not serialize connect
   attempts; the manager's slot gate does.
6. `PortSessionState` and `SessionLifecycleState` carry explicit numeric values pinned to the integers EF
   Core already stores. They stay zero-based; a migration is not needed because pinning the existing values
   preserves every persisted row.
7. `SessionCoordinator.TeardownTimeout` is the one ten-second deadline. `PortService` uses it instead of its
   own literal, so every stop path is bounded identically.
8. `RunningPortIds` and `TrackedPortCount` are deleted. Tests that need the pruning fact use
   `GetSessionGeneration` (zero when no slot exists) and `GetLiveness`.

## Alternatives considered

- **Delete the coordinator's per-port loop handle entirely and let supervision run unobserved.** The
  literal reading of "one gate". It loses cancellation and the ability to await a retry loop during stop or
  dispose, so a stopped port could leave a loop retrying into a manager that has no session. Rejected; the
  handle stays as lifecycle, not as a gate.
- **Move retry and backoff into the manager.** One owner of liveness and its retry policy. It puts policy in
  the mechanism, makes the manager responsible for intent and persisted status, and leaves the coordinator
  as a shell. Rejected; the split is mechanism versus policy.
- **Keep `_supervisions` and rename it.** The second gate remains, and the two registries can still
  disagree. Rejected.
- **Infer `Stopping` from `Closing` after clearing `Session`.** Impossible: the two fields would be
  mutually exclusive. Rejected; the teardown order changed instead.
- **Start the persisted enums at one.** It reads better and matches a fresh sequence. It would reinterpret
  every stored zero as an undefined member, and a migration would rewrite data for no behavioural gain.
  Rejected; the existing zero-based values are pinned.
- **Keep `RunningPortIds` and `TrackedPortCount` for tests.** An API kept alive only by its own tests is
  still dead, and it preserves the second liveness projection. Rejected; the tests assert the replacement
  facts.
- **Keep both stop sweeps and let the caller choose.** Two owners of one result type. Rejected.
- **Wrap the attempt number in a value object now.** `KissConnectionContext` already speaks `int`, and the
  attempt is a counter rather than a validated domain quantity; a wrapper would add a conversion at the
  transport edge without removing a validation risk. Revisit if the number spreads beyond the connector.

## Consequences

- Positive: there is one liveness fact. The coordinator's `PortSessionState.Connected` is a projection of
  `PortSessionLiveness.Live`, so the two owners cannot tell different stories after a fault, a stop, or a
  reconnect.
- Positive: `Stopping` is a real, testable window. A caller can tell "not running" from "being torn down"
  and will not start a second session into a draining one.
- Positive: the attempt sequence has one owner. A stop cannot reset a caller-owned count, and a connector
  reports exactly the sequence the coordinator uses for backoff and status.
- Positive: one sweep produces one result per port, including the ports whose disconnect failed.
- Positive: the persisted enum values are pinned by a mapping test, so reordering a member fails the build
  instead of silently reinterpreting a stored row.
- Negative: the coordinator still holds a per-port loop handle, and a reader may mistake it for the old
  gate. The name, the comments, and this ADR say it owns cancellation and completion only.
- Negative: a one-shot connect reports attempt one, and a supervised run after a fault also restarts at
  one. A connector must treat the number as the position within the current supervision run, not as a
  lifetime count.
- Neutral: `IsRunning` and `GetLiveness` coexist. `IsRunning` is the convenience predicate for callers that
  only need a yes or no.
- Neutral: `StartAsync` keeps a two-argument convenience overload whose attempt is one, so a one-shot or a
  test does not have to name a sequence it does not own.
- Neutral: no schema change. The enums keep their stored integers, and the manager's slot fields shrink by
  one.

## Revisit if

A caller needs a fourth liveness value, such as `Starting`, or the manager begins owning retry policy. Also
revisit if the attempt number must survive a supervision-run boundary (for example, to report a lifetime
reconnect count), or if the coordinator's loop handle starts doing anything beyond cancelling and awaiting
its own loop.
