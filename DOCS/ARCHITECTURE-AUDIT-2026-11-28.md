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
| 5 | W7 | Outbound message and beacon persistence |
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

## W7 — Outbound message and beacon persistence

**Status:** open (Job 5)

### 7.1 — `OutboxMessages` and `Packets.Message` both own delivery state (High)

`OutboxMessageStore` is documented as "the single owner of durable outbound message
state" (`OutboxMessageStore.cs:21-25`) and drives
`Pending/Queued/Acknowledged/…` via `MessageDelivery`;
`PacketStorageService.UpdateOutboundMessageStatusAsync` independently rewrites
`MessageDataRecord.DeliveryStatus`, `RetryCount`, `NextRetryTime` on history rows
(`PacketStorageService.cs:165-197`), fed from
`MessageService.UpdateMessageStatusAsync` (`MessageService.cs:930-944`).

The divergence is already load-bearing: `LoadMessagesAsync` contains three repair
passes for rows whose status disagrees (`MessageService.cs:1171-1177` "legacy pending
→ expired", `:1200-1205` `staleHistory`, `:1298-1303` "repaired on load").

**Fix:** make `Packets.Message` display-only (`LogicalId` + number, not
`DeliveryStatus`/`RetryCount`/`NextRetryTime`), and have every reader join through
`IMessageQueries` by `LogicalId`. That removes all three repair paths.

### 7.2 — Status writes keyed by `(addressee, number)` while the owner keys by `LogicalId` (High)

`FindOutboundMessage` matches `AddresseeBase/AddresseeSsid/Number` only
(`PacketStorageService.cs:290-298`), used by both
`UpdateOutboundMessageStatusAsync` (`:174`) and `EnsureOutboundMessageAsync` when
`logicalId` is null (`:92-95`). Message numbers are explicitly reusable after the
10-minute guard (`OutboxMessageStore.cs:40`, `:318-341`). After reuse, a late status
write for message *N* can land on the *new* pending row for that same peer and number,
and `EnsureOutboundMessageAsync` will silently merge a distinct logical message into
the old row (`:96-101`).

**Fix:** require `logicalId` on both paths; never resolve history rows by number.

### 7.3 — Three services hand-roll "transmit then store" with inconsistent ordering (Medium)

- `MessageService` persists before send (`:319-333`).
- `ObjectService` sends then stores (`:136-147`).
- `BulletinService` sends then stores (`:110-117`).

In the latter two a store failure after `SendPacketAsync` both loses the history row
and aborts the remaining ports' transmissions (`ObjectService.cs:139-141`,
`BulletinService.cs:113-115`). `SendAckAsync` stores after sending inside a
swallow-all catch (`MessageService.cs:477-495`), so an ACK can be on the air and
absent from history.

**Fix:** one `TransmitAndRecordAsync` helper (persist → send → mark), or have
`PortService.SendPacketAsync` own outbound persistence.

### 7.4 — Outbound beacons are never persisted (Medium)

`BeaconTransmissionService` transmits on four paths (`:240`, `:333`, `:390`, `:467`)
and never calls `IPacketStorageService`; `PortService.SendPacketAsync` persists nothing
(`PortService.cs:300-323`). Beacons therefore never appear in `Packets`, while their
`BeaconOutbox` rows do — history is incomplete and there is no record of what was
actually transmitted.

**Fix:** route beacons through the shared record-then-send helper.

### 7.5 — `OutboxMessages` has no retention (Medium)

`OutboxMessageStore.CleanupAsync` (`:222-232`) has no production caller — only tests
(`OutboxMessageStoreTests.cs:139`, `:175`, `:214`). Terminal rows keep `message.Text`
(67 chars) forever, even though `Packets` is pruned at 30 days / 100 k rows
(`PacketStorageService.cs:199-263`) and the maintenance worker runs daily
(`DatabaseMaintenanceWorker.cs:119`).

**Fix:** call `CleanupAsync` from the maintenance sweep after `ExpireAsync`.

### 7.6 — Unbounded pending/due queries (Low)

`GetMessagePacketsAsync` returns an unbounded pending set plus a 500-row window
(`PacketQueryService.cs:173-186`); `GetOpenAsync`/`GetDueAsync` are unbounded
(`OutboxMessageStore.cs:234-264`). Bounded in practice by the 15-minute expiry, but
message-number exhaustion (`ReserveNumberAsync` returns null at 9999 held numbers,
`:332-340`) makes `Queued` rows accumulate with no cap.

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
