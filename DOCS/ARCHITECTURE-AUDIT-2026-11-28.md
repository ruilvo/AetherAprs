<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Architecture and correctness audit — 2026-11-28

Working document. Every item below is a defect to fix, an invariant to establish,
or a rule the codebase must obey afterwards. An item stays listed until it is
implemented, built, tested, and committed.

## Goal

One owner per piece of mutable state, one code path per operation, no duplicated
persistence, no unobserved background work, no state machine spread across ad-hoc
`switch` statements. Where the current code disagrees with that, the code changes —
not the documentation.

## Non-negotiables

1. **Single owner.** Every piece of mutable runtime state (port intent, modem
   instance, session status, map viewport, settings snapshot, tracking state) has
   exactly one owning component. Everyone else reads through that owner's contract.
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
10. Everything user-facing is localized in all eight `.resx` files.

---

## W1 — Compass is wrong: rotating needle instead of rotating rose

**Status:** done

Real orienteering-compass semantics, implemented as specified below. The rose
rotates so `N` tracks true north, the station is a marker placed on the rose at its
absolute bearing, and the needle is fixed and points up. `RelativeBearingDegrees`
is gone; `CompassRoseAngleDegrees` and `StationBearingDegrees` replaced it, and no
other code computes a "relative bearing".

### The defect that was fixed

`Views/Pages/PacketDetailsPage.axaml` drew a **fixed** ring and **fixed** cardinal
labels and rotated a single needle by `RelativeBearingDegrees`. North was always at
the top of the screen regardless of where the phone pointed, so the instrument could
not be used to orient the operator.

### Design

| Property | Formula | Meaning |
| --- | --- | --- |
| `CompassRoseAngleDegrees` | `heading.HasValue ? NormalizeDegrees(-heading.Value) : 0` | Render rotation of the whole rose. |
| `StationBearingDegrees` | `bearing` (normalized) | Placement of the station marker *on the rose*. |

Visual structure (single `Canvas`, 120×120, centre at (60,60)): fixed outer ring,
rotating rose canvas holding the cardinal labels plus the station-marker canvas,
fixed lubber line from (60,60) to (60,14), fixed hub.

### Acceptance

- `N` reads to true north; turning the phone east rotates `N` to the left.
- Facing the station leaves the station marker at the top of the ring.
- No compass sensor: rose stays at 0 (north up) and the marker shows the absolute bearing.
- Covered by `PacketDetailsViewModelTests`: rose angle from heading, station marker
  bearing, and the no-heading / no-location cases.

---

## W2 — Position format default must be uncompressed

**Status:** done

`AprsSettings.DefaultPositionFormat = PositionFormat.Uncompressed` is now the only
declaration. `AprsSettings`, `AprsSettingsDocument` and `SettingsViewModel` all read
it; none of them repeats the literal.

`SettingsValidation.PositionFormat` rejects an undefined enum value in both graphs, so
an out-of-range number in `appsettings.json` cannot silently become an uncompressed
report with the wrong precision. `AprsSettingsDefaultsTests` covers the default, the
three legal values, and the rejection.

### Remaining duplication in this area

See W5: `AprsSettingsDocument` still duplicates *every other* default as a literal.


---

## W3 — Use `Stateless` for state machines

**Status:** todo

Ad-hoc state handling exists in at least two places: port session transitions
(`Services/Ports/PortSession.cs` with its own trigger/transition table) and the
application/startup lifecycle. These are hand-rolled edge tables with manual
`CanFire`/`TryFire` plumbing.

### Required

- Add `Stateless` to `Directory.Packages.props` and reference it from the project
  that owns the state machine.
- Model port session lifecycle and application lifecycle as `StateMachine<State, Trigger>`
  with explicit `PermittedTriggers`, guarded transitions, and
  `OnUnhandledTrigger` making an illegal transition observable instead of silent.
- Keep a single transition entry point that the owner calls; nothing else mutates state.
- External (cross-thread) transitions go through `FireAsync` on the owner's
  serialization point; re-entrancy must not be possible.

### Acceptance

- No hand-written transition table remains for the migrated machines.
- Illegal transitions are reported through diagnostics, not swallowed.
- Existing behaviour tests pass unchanged in intent.

---

## W4 — Single lifecycle owner for ports

**Status:** done (commit `3863260`)

`SessionCoordinator` is the only component that starts or stops a modem. `PortService`
is a facade, `PortTransmitPolicy` asks the supervisor, `PortSessionController` resolves
configuration per connect. Leftover checks from the audit of this area are tracked
under W5+.

---

## W5 — Settings persistence and defaults

**Status:** pending audit

---

## W6 — Data layer: one writer, one reader

**Status:** pending audit

---

## W7 — Location, map, and render pipelines

**Status:** pending audit

---

## W8 — Messaging, objects, beaconing, transmission

**Status:** pending audit

---

## W9 — Bluetooth and platform transports

**Status:** pending audit

---

## W10 — ViewModels, Views, disposal

**Status:** pending audit

---

## Rules to enforce in review

- A new subscription without an unsubscribe path is a blocker.
- A second start/stop/load/save path for the same state is a blocker.
- A `switch` over lifecycle states outside the owning state machine is a blocker.
- A default repeated in two files is a blocker.
