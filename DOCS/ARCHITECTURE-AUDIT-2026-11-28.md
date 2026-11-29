<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Architecture and correctness audit — 2026-11-28

Working document. Every item below is a defect to fix, an invariant to establish,
or a rule the codebase must obey afterwards. An item stays listed until it is
implemented, built, tested, and committed. Work is grouped into jobs; each job is
one commit.

## Goal

One owner per piece of mutable state, one code path per operation, no duplicated
persistence, no unobserved background work, no state machine spread across ad-hoc
`switch` statements. Where the current code disagrees with that, the code changes —
not the documentation.

## Non-negotiables

1. **Single owner.** Every piece of mutable runtime state (port intent, modem
   instance, session status, map viewport, settings snapshot, outbound message
   delivery, tracking state) has exactly one owning component. Everyone else reads
   through that owner's contract.
2. **Single path.** If two call sites can achieve the same effect, one of them is
   wrong. Operations are reachable through one entry point only.
3. **No check-then-act across an await** on shared state unless the owner serializes it.
4. **No `async void`** except UI event handlers that catch and log.
5. **No fire-and-forget** task without a recorded owner and an observation of failure.
6. **No direct EF Core access** from feature services, ViewModels, or Views.
7. **State machines use `Stateless`.** See W3.
8. **Every subscription has a matching unsubscription** on the owning object's
   disposal path.
9. **Defaults live in exactly one place.**
10. **Retention and cleanup report failure**, never swallow it into a success log.
11. Everything user-facing is localized in all eight `.resx` files.

## Job order

| Job | Work items | Theme |
| --- | --- | --- |
| 1 | W1, W2 | Compass rose; uncompressed default — **done** |
| 2 | W4 remainder | Port/session lifecycle hardening - **done** |
| 3 | W5 | Settings and port-configuration ownership - **done** |
| 4 | W6 | Data layer: query shape, indexes, retention - **done** |
| 5 | W7 | Outbound message and beacon persistence - **done** |
| 6 | W3 | Stateless for the port and application state machines |
| 7 | W8 | Location, map, render pipelines |
| 9 | W9 | Bluetooth and platform transports |
| 10 | W10 | ViewModels, Views, disposal, UI-driven persistence |

---

## W1 — Compass: rotate the rose, not the needle

**Status:** done (commit `618d10d`)

The rose rotates by the negated heading so `N` tracks true north on screen, the
station is a marker placed on the rose at its absolute bearing, and the needle is a
fixed lubber line pointing up. `RelativeBearingDegrees` is deleted.

| Property | Formula | Meaning |
| --- | --- | --- |
| `CompassRoseAngleDegrees` | `heading is null ? 0 : NormalizeDegrees(-heading)` | Render rotation of the whole rose. |
| `StationBearingDegrees` | `NormalizeDegrees(bearing)` | Placement of the station marker *on the rose*. |

Covered by `PacketDetailsViewModelTests`: rose angle from heading, station marker
bearing, no-heading case, no-location case.

---

## W2 — Position format default is uncompressed

**Status:** done (commit `618d10d`)

`AprsSettings.DefaultPositionFormat = PositionFormat.Uncompressed` is the only
declaration; `AprsSettings`, `AprsSettingsDocument` and `SettingsViewModel` read it.
`SettingsValidation.PositionFormat` rejects an undefined value so an out-of-range
number cannot reach the serializer's default branch.

---

## W3 — Use `Stateless` for state machines

**Status:** open (Job 6)

Ad-hoc state handling exists in at least two places: port session transitions
(`Services/Ports/PortSession.cs` with its own trigger/transition table) and the
application/startup lifecycle. These are hand-rolled edge tables with manual
`CanFire`/`TryFire` plumbing.

### Required

- Add `Stateless` to `Directory.Packages.props` and reference it from the project that
  owns the state machine.
- Model port session lifecycle and application lifecycle as
  `StateMachine<State, Trigger>` with explicit `PermittedTriggers`, guarded
  transitions, and `OnUnhandledTrigger` making an illegal transition observable
  instead of silent.
- Keep a single transition entry point that the owner calls; nothing else mutates state.
- External (cross-thread) transitions go through `FireAsync` on the owner's
  serialization point; re-entrancy must not be possible.

### Acceptance

- No hand-written transition table remains for the migrated machines.
- Illegal transitions are reported through diagnostics, not swallowed.
- Existing behaviour tests pass unchanged in intent.

---

## W8 — Location, map, and render pipelines

**Status:** pending audit (Job 7)

---

## W9 — Bluetooth and platform transports

**Status:** pending audit (Job 9)

---

## W10 — ViewModels, Views, disposal

**Status:** pending audit (Job 10)

Known at the time of writing:

- `PortItemViewModel` toggle handling — see 4.13.
- `HomePage` map viewport save/restore — done as part of commit `3863260`; verify it
  still holds after the map work in W8.

---

## Rules to enforce in review

- A new subscription without an unsubscribe path is a blocker.
- A second start/stop/load/save path for the same state is a blocker.
- A `switch` over lifecycle states outside the owning state machine is a blocker.
- A default repeated in two files is a blocker.
- A persistence write that is not derived from the owning snapshot is a blocker.
