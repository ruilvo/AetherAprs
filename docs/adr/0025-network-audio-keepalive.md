<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0025: Foreground keep-alive reason for network audio ports

## Status

Accepted — 2026-11-29

## Context

A soundcard port that is running needs the app to keep capturing. An Icom network port needs more: an open UDP
session, a keepalive, and a receive stream that must not be torn down by the OS. Android will freeze or kill
background work, so both cases need a foreground service with a notification.

The codebase has a specific, deliberate pattern for this. `AGENTS.md` records it as `A008`: *hold a
keep-alive **reason**; never name `IForegroundService` from feature code.* Feature code does not start a
service; it declares why the app must stay awake, and one owner in the platform layer translates reasons into
service state. This keeps Android lifecycle concerns out of `Services/`, `ViewModels/` and the modem layer,
and it means the notification text is a localized function of the reasons currently held.

`A019` (newly added to `AGENTS.md` mid-project) additionally requires the manifest to declare the
foreground-service and notification permissions. M2 and M6 both need this to be in place.

Two distinct reasons are needed, and they are genuinely different in the operator's eyes:

- **Capturing audio** — the app is listening to a microphone or interface. The operator expects audio to keep
  flowing.
- **Maintaining a radio session** — the app is holding a network connection to a radio. The operator expects
  the connection not to drop, and expects to be told a remote radio is connected.

A third, existing reason exists for packet/beacon activity and is not changed by this roadmap.

## Decision

**Add two keep-alive reasons and use the existing reason mechanism; do not introduce a service dependency
into the modem or transport layers.**

Rules:

1. **`KeepAliveReason` gains `AudioCapture` and `RadioSession`**, alongside the existing values. Names
   describe the operator-visible fact, not the mechanism.
2. **The DSP worker and the Icom session acquire a reason when they start work and release it when they stop.**
   They hold a small token/lease from a `IKeepAliveCoordinator` (in `Services/Lifecycle/`), not a service
   reference. `A008` holds: no feature file names `IForegroundService`.
3. **Reasons are reference-counted and composable.** Two ports capturing hold the reason twice; stopping one
   releases one. The notification shows the union of held reasons, localized. This prevents the classic bug
   where one port stopping kills the service under another.
4. **Reason acquisition is part of "started", not of "starting".** A port that fails to open its device
   releases immediately, so a failed start cannot leave a service running with nothing to do.
5. **The service is stopped when no reasons remain.** Explicitly, not by timeout — a timeout either kills
   legitimate work or leaves a zombie service.
6. **Manifest permissions are declared** (`FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_MICROPHONE` for capture,
   `FOREGROUND_SERVICE_CONNECTED_DEVICE`/`dataSync` as appropriate for the network session, and
   `POST_NOTIFICATIONS`). The specific types are chosen to match Android 14+'s foreground-service type
   requirements; `A019` enforces presence, and the architecture test is the gate.
7. **Capture and session types are declared per service instance**, not one permissive type for everything —
   Android validates the declared type against the work being done, and a mismatch is a runtime crash on
   recent versions.
8. **The notification is localized and low-importance**, with content text derived from the reasons. No new
   channel per port; one channel, text composed from reasons.
9. **Battery honesty.** The notification states that audio capture or a radio session is active, because the
   operator's remedy (stop the port) must be discoverable from the notification.

## Alternatives considered

- **Have the modem or the Icom session start the foreground service directly.** Simpler to trace, and the
  reason mechanism exists precisely to prevent it. Rejected: it puts Android lifecycle in the DSP layer,
  breaks `A008`, and makes the notification text a per-feature decision.
- **One reason for everything ("AetherAprs is running").** Least code. Rejected: the text becomes
  uninformative and the operator cannot tell why the app is awake.
- **No foreground service; rely on the audio focus and the OS.** Unreliable — Android will freeze the app
  when the screen is off, which is exactly when a radio link matters.
- **A single service type for both capture and network.** Fewer manifest entries. Rejected: Android 14+
  enforces the declared type against the work performed.
- **Keep the app awake with a wake lock instead.** `A014`–`A019` require any `.Acquire()` to have a timeout
  and the pattern is discouraged relative to a foreground service. Rejected.

## Consequences

- Positive: the existing reason mechanism does the work; no new architecture, and `A008` continues to hold.
- Positive: reference counting means two ports stop independently, which is required by ADR-0008's model.
- Positive: localized, informative notification that tells the operator how to stop the work.
- Negative: two more reasons means the notification's text composition grows and needs a localization pass
  in all eight languages for each combination — tested by `StringsResourceTests`, which is the safety net.
- Negative: Android 13+ requires `POST_NOTIFICATIONS` at runtime; a denied permission must not prevent
  capture, only degrade the notification. That path needs its own handling and test.
- Negative: foreground-service type declarations are firmware-version-sensitive; getting them wrong is a
  crash rather than a warning. Mitigated by the `A019` architecture test and by testing on the target API
  level.
- Neutral: no persisted change.

## Revisit if

Android changes its foreground-service type validation again (it has changed twice in recent releases), or if
a third kind of keep-alive appears that does not fit "capture" or "session" — at which point a new reason is
added, which is the designed extension point.
