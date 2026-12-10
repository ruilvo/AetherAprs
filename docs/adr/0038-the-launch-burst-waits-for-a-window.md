<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0038: The launch burst waits for a window

## Status

Accepted — 2026-12-09

## Context

ADR-0037 moved every permission prompt to launch and made the burst cover every
`PermissionKind`. The schedule was right and the burst was complete, but it never reached
the operator. A release installed on a device asked for nothing.

The reason is where the sequence starts. `App.OnFrameworkInitializationCompleted` starts
the ordered sequence with a fire-and-forget task, and on Android Avalonia calls that from
`MainActivity.OnCreate`. By the time the `permissions` step runs, the activity has only
just been constructed. `AndroidPermissionService.RequestAsync` needs
`MainActivity.Instance` to host the dialog, and it answers `Unavailable` when the activity
is missing or destroyed. Every kind therefore came back unavailable, the step logged six
information lines about a platform that could not do it, and no `RequestPermissions` call
was ever made.

The defence that covered this was the wrong shape. `Unavailable` was reported to
`PermissionAttentionService`, which treats "not denied" as "nothing outstanding", so the
home banner stayed quiet too. Nothing anywhere recorded that the operator had never been
asked.

The burst also had a second way to prompt, in `LocationTrackingService.StartAsync`, which
asked for `BatteryOptimization` again when tracking started. On a device where the burst
did work, that sent the operator back to the battery settings page they had already
answered.

## Decision

**The burst waits for a prompt gate that the host opens when a window can host a dialog,
asks once, and records what it could not ask instead of reporting it as an answer.**

1. `IPermissionPromptGate` is a port with one member, `WaitAsync(CancellationToken)`. The
   burst waits on it before it asks anything, so no request can reach a platform that has
   no window yet.
2. `HostPermissionPromptGate` is the implementation the composition root registers. It
   starts closed, `Open` releases every waiter, and it remembers one pending opening so a
   host that opened the gate before the burst started to wait is not a lost signal.
3. `App` opens the gate on the first startup step that is not the burst, so a host with no
   window still answers its prompts, and the steps that must precede the burst still do.
   `MainActivity` opens the same gate in `OnCreate`, which is the first moment the activity
   can attach a dialog.
4. A kind that answers `Unavailable` is not reported as an operator decision, and it is not
   treated as settled either: it stays on `StartupPermissions.Unasked`, which is what a
   later launch and the banner read.
5. The burst writes one `Information` line, "Asked for N of M permissions", only when it
   asked at least once. The release check asserts that line, because a burst that cannot
   prompt leaves the app booting and drawing while the operator sees nothing — exactly the
   failure this ADR exists to catch.
6. `LocationTrackingService` no longer asks for `BatteryOptimization`. The exemption belongs
   to the burst, which already asks for it.

## Alternatives considered

- **Start the sequence from `MainActivity.OnResume` instead of the framework callback.**
  This fixes the window, and loses the ordering guarantee: the map is created during
  `OnCreate`, so its first frame would read settings before the database step ran.
- **Retry the burst until something is asked.** The step is optional and the session step
  must follow it, so a retry loop that waits for a window holds the port and session arming
  open behind a dialog the operator may ignore. Waiting once, then recording what is owed,
  keeps startup bounded.
- **Make `AndroidPermissionService` queue the request until an activity appears.** That
  moves a scheduling decision into the platform adapter, and the adapter would then hold a
  request that the queue's own lifetime cannot abandon; the activity-owned queue exists
  precisely so a late answer cannot settle the wrong waiter (ADR-0032).
- **Treat `Unavailable` as a denial so the banner shows something.** It would warn about a
  permission nobody refused, and it would tell the operator to open a settings page that
  cannot fix a prompt that was never shown.
- **Assert on `dumpsys package` permission state in the release check.** The emulator grants
  some permissions at install time, so the state does not distinguish a burst that asked
  from one that could not.

## Consequences

- A cold start now reaches the operator once the activity exists, and the burst's six
  kinds are answered in one sitting, which is what ADR-0037 intended.
- Startup no longer blocks on the window: the burst's step completes even when nothing
  could be asked, so the session still arms and the app still becomes usable.
- "Not asked" is now a state the app remembers rather than a silent log line. It does not
  yet retry inside a run; the next launch asks again.
- The release check gained a fifth fact. An APK that boots, draws and persists settings but
  asks for nothing now fails CI instead of shipping.
- `LocationTrackingService` lost its battery request, so starting tracking no longer sends
  the operator to the battery settings page a second time.

## Revisit if

A foreground service needs to prompt without an activity (ADR-0032 already names this as the
point where the queue's ownership model would change), or the operator feedback is that the
burst should not run at all until a first-run screen has explained each permission.
