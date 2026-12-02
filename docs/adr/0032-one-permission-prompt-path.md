<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0032: One permission prompt path

## Status

Accepted — 2026-12-02

## Context

Android shows one permission dialog at a time and delivers the answer on a callback that belongs to the
activity, not to the request. `PermissionRequestQueue` exists for exactly that fact: it serializes prompts,
gives every request an id, and refuses to settle a request whose id is not the pending one. Its own
documentation states the invariant: overlapping prompts would let one answer settle the wrong waiter.

The application still had a second mechanism. Location and background location called
`RequestPermissions` through `RequestPermissionsAndWaitAsync`, outside the queue's gate, with two fixed
request codes and a process-global `static event Action<int, string[], Permission[]> OnPermissionResult` on
`MainActivity`. An activity instance's result could reach any listener in the process, and a second
implementation could subscribe to the same code and settle the wrong wait. The event also outlived the
activity that owned the dialog.

The request itself was described in several places. `MainActivity` and `ActivityPromptHost` carried their
own arrays of Android permission names, `AndroidPermissionService` read the same names again for grants and
rationale, and the fine-or-coarse rule for location was a `bool requireAny` parameter rather than a fact
about the kind. Adding a `PermissionKind` therefore required edits in several files and nothing failed if one
was missed; the catch-all arms reported a new kind as background location, as false, or as abandoned.

The prompt mechanism is expensive to reverse: it changes which dialog the operator sees and which request a
late answer is allowed to settle. This ADR records the replacement.

## Decision

**Every runtime permission prompt goes through `PermissionRequestQueue`, and the kind owns the request
shape.**

1. `PermissionRequestQueue` is the only serialization point. `ActivityPromptHost.Show` is the only caller of
   `RequestPermissions`; it takes the name array from the kind and records the request id.
2. Location and background location join the queue. `RequestPermissionsAndWaitAsync`, the fixed request
   codes, and the static `OnPermissionResult` event are deleted. No completion mechanism other than the
   queue's `Complete(requestId, granted)` remains.
3. `PermissionKindMapping.GetRequestShape(PermissionKind)` is the one table of Android permission names and
   the `PermissionSatisfaction` rule (`All` or `Any`). `IsSatisfied` applies that rule to the grant results.
   The table lives in the core library because the core owns `PermissionKind`; the Android head and the tests
   read it through the same internal contract. `BatteryOptimization` has an empty array because it is a
   settings intent, not a runtime permission.
4. `OnRequestPermissionsResult` has one branch: take the kind from the host, evaluate the grants with the
   kind's satisfaction rule, record the telemetry line, and complete the queue request. There is no second
   event and no legacy request-code branch.
5. `MainActivity`'s notification, Bluetooth, audio, location and background-location helpers are thin
   `PromptForAsync(kind)` calls. `AndroidPermissionService` remains the gateway for the platform gate,
   permanent-denial classification, battery settings and application settings.
6. Every switch over `PermissionKind` names its members. An unknown member throws instead of silently
   reporting background location, `false`, or `Abandoned`.
7. `SingleFlightPromptHost` makes overlap a test failure: its `Show` throws when a second prompt is shown
   before the first is answered. The source-text rule `A026` (`RequestPermissions(` allowed only in
   `ActivityPromptHost.Show`) is the matching build-time guard, added with T-014.

The queue is deliberately kept in the activity's lifetime. A destroyed activity abandons its pending request
through `PermissionRequestQueue.Close`; a new activity creates a new queue, so a late answer from the old
dialog cannot settle a request the new activity started.

## Alternatives considered

- **Keep the static event for the location path.** It is the shortest change and the location result codes
  already exist. Rejected: it preserves exactly the process-global completion mechanism and the race the
  queue was built to remove. Location is not special enough to own a second mechanism.
- **Add a `bool requireAny` parameter to `IPermissionPromptHost.Show`.** The host would learn a rule that
  belongs to the kind, and two adjacent kinds' calls could swap the flag silently. Rejected; the
  satisfaction mode is data on the kind.
- **Keep a per-kind permission array in `MainActivity` or `ActivityPromptHost`.** It works until a kind is
  added or a manifest permission is renamed, and then nothing fails. Rejected; the table is the one home.
- **Use `ActivityResultContracts.RequestMultiplePermissions` instead of `RequestPermissions`.** It is the
  modern AndroidX API, but it would introduce a second completion mechanism and still need a queue to
  serialize dialogs. Replacing the queue is a larger change with no reduction in owners. Rejected for this
  decision; revisit if the queue's id matching becomes unnecessary.
- **Move the whole gateway into the core library now.** A core `PermissionGateway` would be easier to
  construct in a desktop test. The platform facts it needs — SDK-level gates, `ShouldShowRequestPermissionRationale`,
  the battery and application-settings intents — all require the activity and the Android SDK, so the move
  would either add a wide platform interface or leave a thin Android adapter with the same lifetime problem.
  Rejected for now; the queue is the testable seam, and the Android gateway stays the adapter that touches
  the activity.
- **Put `BatteryOptimization` through the queue.** It produces no runtime permission result; the system opens
  a settings page and the answer arrives outside the callback contract. Rejected; it stays a settings intent.
- **Keep the legacy request-code branches for telemetry.** A fixed code duplicates the kind the host already
  recorded, and the two can disagree after a queue id collision. Rejected; the queue path records telemetry
  once.

## Consequences

- Positive: there is one place where a prompt can be outstanding. A location request now waits behind a
  notification prompt instead of racing it, so an answer can only settle the request that produced it.
- Positive: the kind carries its permissions and its all-or-any rule. A new kind with a missing table entry
  fails loudly, and a renamed manifest permission has one edit site.
- Positive: no process-global event survives an activity. Teardown abandons the queue's waiter instead of
  leaving a static subscriber to settle a later request.
- Positive: the same `SingleFlightPromptHost` seam is usable by every future prompt path, and `A026` turns a
  second `RequestPermissions` call site into a build failure once T-014 lands.
- Negative: a location prompt can be delayed by an unrelated prompt. The queue's fairness is arrival order,
  and the caller's 30-second timeout bounds the wait; this is the cost of never overlapping dialogs.
- Negative: `BatteryOptimization` still bypasses the queue because it is a settings intent. "Every prompt
  path" in this ADR means every runtime permission prompt; the battery path is tested separately as a
  settings action.
- Neutral: `AndroidPermissionService` still reaches `MainActivity.Instance` for the platform facts. That
  ambient access is a separate finding (`C2-034`) and is not made worse by this decision.
- Neutral: the seam test drives the production queue through a small test gateway. The production gateway's
  single call site is guarded by `A026`, so the dynamic and textual guards cover different halves of the
  invariant.

## Revisit if

AndroidX's Activity Result API becomes the only supported prompt mechanism and the queue's id matching can be
deleted, or a second platform head needs the same permission gateway and the Android-only adapter becomes a
duplication. Also revisit if a non-activity component must prompt (for example, a foreground service) and the
queue has to survive activity recreation with a different ownership model, or if `BatteryOptimization` becomes
a runtime permission that returns through `OnRequestPermissionsResult`.
