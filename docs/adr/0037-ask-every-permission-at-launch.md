<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0037: Ask every permission at launch

## Status

Accepted — 2026-12-05

## Context

ADR-0032 gave every runtime prompt one path, the `PermissionRequestQueue`, and that part held. It
did not decide *when* the prompts happen, and a later change answered that question by accident: a
commit titled "request port permissions when the port is used" replaced the launch burst with the
union of the enabled ports' requirements, and added `IPortPermissionPrompter` so enabling a port
later would prompt again.

That second half reintroduced the shape ADR-0032 removed. There were again two moments a permission
could be asked for, described by two different tables, and the operator's experience depended on
which one reached them first.

The consequence was a first launch that asked for nothing. A fresh install has no enabled port, so
the union was empty, and `PortStartupPermissions` returned early with "No port is enabled, so
startup requests no port runtime permission." Location — which the map needs on the first frame,
before any port exists — was not in any port's requirement list at all, so it was never requested by
that path under any configuration. The release therefore opened without a location prompt.

## Decision

**Launch asks for every permission the application can use, once, in a fixed order, and no port
asks for permissions afterwards.**

1. `StartupPermissions.AllRequestedKinds` is the one list: notifications, Bluetooth, audio,
   location, background location and battery optimization. It is every member of
   `PermissionKind`, asserted by a test, so a permission added later is requested without anyone
   remembering to add it to a port's requirements.
2. The launch burst is not derived from configuration. A denial degrades the feature that needs the
   permission; it does not stop startup.
3. `IPortPermissionPrompter`, `PortPermissionPrompter`, the per-port `PortPermissions` table and the
   three call sites in `PortService` are deleted. A port that runs either already has its permission
   or the operator has already been asked and refused.
4. The order is the one an operator can follow: what the application is, then the hardware it talks
   to, then location, then the background and battery relaxations, which only make sense once the
   foreground grants exist. Background location is asked after foreground location because Android
   only offers "all the time" once fine location is held.
5. The prompt mechanism is unchanged: every dialog still goes through `PermissionRequestQueue`, as
   ADR-0032 requires. Only the schedule moved.

## Alternatives considered

- **Keep the port-derived burst and add location to it.** This fixes the symptom and leaves the
  first launch still prompting for nothing on a fresh install, because there is still no enabled
  port. The operator would have to create a port before being asked for the permission the map
  needs.
- **Keep `IPortPermissionPrompter` as a safety net for a permission added to a port later.** A
  permission that is missing from the launch list is a bug in the list, and the list is asserted
  against the enum. A second path would hide that bug behind a prompt in the middle of an action
  instead of failing a test.
- **Ask each permission when its feature is first used.** This is the "interruption" model: a dialog
  appears while the operator is trying to do something else, and the answer decides whether the
  action they just took works. It also cannot express "the map needs location before you touched
  anything".
- **Ask only the foreground permissions at launch and defer background and battery.** Background
  location is granted through a settings page on Android 11+, so it is already distinct; asking it
  in the same burst keeps the operator in one mental context instead of sending them to settings
  later, from a map that appears broken.
- **Keep `PortPermissions` for the consequence text.** The per-kind consequence now lives in
  `StartupPermissions.Consequence`, and it covers every kind, including the two no port ever needed.

## Consequences

- A first launch asks for all six permissions. The operator answers six dialogs before the map is
  usable, which is the price of not meeting them later.
- A denied permission no longer has a second chance triggered by an action; the attention banner and
  the application settings page are the only recovery paths. That matches what Android offers for a
  permanent denial anyway.
- `PortService` lost a constructor parameter and three call sites, so enabling a port is now purely a
  session action with no prompt side effect.
- The tests that proved the prompter asked for a port's permissions are deleted with it, and the new
  `StartupPermissionsTests` proves instead that the launch burst covers every `PermissionKind`
  member, asks once per kind, and orders foreground location before background location.
- ADR-0032's single-queue decision still stands; this ADR supersedes only its implicit "prompts
  happen where the feature is used" reading.

## Revisit if

Android changes background location to a runtime grant that can be requested directly, or the
operator feedback is that six dialogs at launch is worse than fewer prompts with clearer context. A
middle ground would be a first-run screen that explains each permission before the system dialog, not
a return to prompting mid-action.
