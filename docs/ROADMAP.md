<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# AetherAprs Roadmap — Execution Order

| Field | Value |
|---|---|
| Status | Proposed |
| Date | 2026-12-02 |
| Author | Rui Oliveira |
| Scope | Nine phases, T-001 through T-121 |
| Decisions | 38 ADRs in `docs/adr/` |
| Supersedes | The 2026-11-29 roadmap (absorbed; M1–M7 kept, foundation phase added) |

This document is the work order for the next phase of AetherAprs. It is a single ordered task list.
Every task is specified so that it can be executed without design decisions: the files to touch, the
types to write, the tests to add, the code to delete, and the condition that proves it is finished.

Read it with `docs/adr/` open. The roadmap sequences the work; the ADRs hold the reasoning and the
irreversible choices. Where a task says "see the ADR", the detail lives there and is not repeated.

Supporting analysis, not required to execute a task:

- `docs/audits/architecture-review.md` — the three seams the foundation phase repairs.
- `docs/audits/ui-and-async-review.md` — UI, wiring and async findings.
- `docs/audits/seam-test-strategy.md` — the test plan the foundation phase installs.
- `docs/audits/deslop-ledger.md` — every finding as a row with an ID. Task rows cite those IDs.

---

## 1. How to execute a task

This section is the contract. A task that violates it is not finished, however clean the code looks.

### 1.1 The loop

For **one** task, in this order:

1. **Read four things.** `AGENTS.md`; the task below; the ledger row for each `Closes` ID in
   `docs/audits/deslop-ledger.md`; any ADR the task cites.
2. **Confirm the tree is clean.** `git status --short` must show nothing you did not intend. If it
   shows someone else's work, stop and report — do not fold it in.
3. **Establish the safety net.** If the task changes behaviour, write the test from its *Write these
   tests* section first and watch it **fail** for the stated reason. If the task is a pure
   refactor, confirm the named existing tests pass before you start.
4. **Change the code.** Only the files under *Files*. Bottom-up: types, then the mapper, then the
   service, then the view model, then the view. Every intermediate state must compile.
5. **Delete what the task says to delete.** Not `[Obsolete]`, not a shim, not `#if`. Delete.
6. **Build and test.**
   ```powershell
   dotnet build AetherAprs.slnx
   dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --no-build
   ```
   Zero warnings. All green, including `AetherAprs.Tests.Architecture` (it scans source *text*, so it
   fails on a forbidden symbol in a comment too).
7. **Update the ledger.** Mark each closed ID with the commit hash in
   `docs/audits/deslop-ledger.md`. A finding you did not close gets `Deferred` and a reason.
8. **Commit and report.** One commit per task. Commit subject `type(scope): summary`
   (`fix(ports):`, `refactor(viewmodels):`, `delete(docs):`). Body lists the closed IDs and the
   invariant restored. Then report in the five-line format of §1.5.

### 1.2 Hard rules

| Rule | Consequence of breaking it |
|---|---|
| `ArchitectureBaseline.Entries` stays empty | Never add an entry to make a violation pass. Reorder tasks instead. Fixing a violation is the only option. |
| Never delete, `Skip`, or weaken a test | If a test disagrees, see §1.3. |
| Never `[Obsolete]`, never a forwarding shim, never `#if` | There is no external consumer of this library. Dead code is a finding. |
| One primary type per file; file name = type name; namespace = folder path | A renamed type moves with its file in the same commit. |
| Every new file carries a REUSE SPDX header | Code and AXAML `GPL-3.0-or-later`; docs `CC-BY-SA-4.0`; JSON gets a `.license` sidecar. `pre-commit run reuse-lint-file --all-files` is the gate. |
| Every new user-facing string lands in `Strings.resx` **and** all seven `Strings.*.resx` | Identical key sets, identical format arguments. `StringsResourceTests` enforces both. |
| Every new persisted enum declares explicit numeric values | Plus a test asserting the mapping. `T2` findings exist because this was not done. |
| Every switch over a closed set is exhaustive, or its `default` throws | A `default` that returns a fallback silently absorbs the next member. |
| Never query with `DateTimeOffset`; persist `DateTime` UTC | `UtcDateTimeValueConverter` throws on `DateTimeKind.Local`. |
| Do not reformat a file you did not otherwise change | The diff noise hides the real change. |
| Do not change the behaviour of anything the task does not name | Report it as a new ledger row instead. |

### 1.3 When a test disagrees

A failing test is telling you behaviour moved. Decide which document is wrong:

- If the task is a refactor: the test is right and your change is wrong. Fix the change.
- If the task deliberately changes behaviour: the old test asserted the old behaviour. Rewrite it to
  assert the new behaviour **in the same commit**, and say so in the commit body. Never delete it.

### 1.4 When to stop

Stop and report, do not choose, if any of these is true:

- The task needs a persisted-data migration whose correctness you cannot prove from the code in front
  of you.
- Two tasks in this list contradict each other.
- The task's *Files* list is insufficient and you need to touch something outside it.
- You cannot make the named test fail before the fix.
- You would have to add an architecture-baseline entry.

### 1.5 Report format

Five lines, nothing longer:

```
## T-0xx: <one-sentence invariant restored>
Closes: C2-001, T2-001
Changed: <what moved and where it lives now>
Deleted: <types/files removed, or "none">
Tests: 3431 -> 3438 (7 added). Build clean, architecture green.
```

### 1.6 How to read a task

Every task has the same shape.

| Field | Meaning |
|---|---|
| **Size** | S = 1–2 files; M = one subsystem; L = several subsystems; XL = cross-cutting (ADR-0030). |
| **Depends on** | Task IDs that must be committed first. Never start a task whose dependency is open. |
| **Closes** | Ledger IDs in `docs/audits/deslop-ledger.md`. |
| **ADR** | `none`, or the decision that must be written in the same commit. |
| **Files** | The complete list of files you may touch. |
| **Do exactly this** | Numbered steps. Follow them in order. |
| **Write these tests** | Name, setup, and the assertion. Write them before the code. |
| **Do not** | The specific mistakes this task invites. |
| **Done when** | The checklist. All boxes, or the task is not done. |

---

## 2. Current state, as verified

These facts were read from the production source, not assumed. They are the starting line and they
constrain every task below.

Verified at `HEAD` = `b12d70d`: `dotnet build AetherAprs.slnx` → **0 warnings**;
`dotnet test` → **3431 passed, 0 failed, 0 skipped**.

### 2.1 The AFSK stack

| File | What it is | What it cannot do |
|---|---|---|
| `AetherAprs/Modems/Afsk/AfskModulator.cs` | `static class` with `MarkFrequencyHz = 1200.0`, `SpaceFrequencyHz = 2200.0`, `BaudRate = 1200` all as `const`; one `Modulate(ReadOnlySpan<byte> bits, int sampleRate, double amplitude)` | No mode, no baud, no deviation, no tone pair, no TX level |
| `AetherAprs/Modems/Afsk/AfskDemodulator.cs` | Fixed sample grid: `_samplesPerBit = (double)sampleRate / AfskModulator.BaudRate`, per-bit DFT, NRZI decode | No timing recovery, no filtering, no AFC, no tuning indication. Its own XML comment says: "A PLL for real-world sample-clock drift is a later slice." |
| `AetherAprs/Modems/Afsk/HdlcFramer.cs` | `HdlcFramer` + `HdlcDeframer`: flag `0x7E`, CRC-16/X.25 reflected (`0x8408`, init `0xFFFF`, residue `0xF0B8`) | Nothing mode-specific — this layer is baud-agnostic and reusable as-is |
| `AetherAprs/Modems/Afsk/AfskModem.cs` | `IAprsModem`: PTT keying, TX delay/tail, slottime + persist, TX hold-off, RX pipeline to `Ax25Parser` | Takes global singleton audio and PTT; no mode concept |

The demodulator today decodes only a signal produced by this project's own modulator. Against a real
radio with sample-clock drift, a carrier offset or band noise it is untested and expected to be poor.
That is the single most important sentence in this document, because it means "add more modes" without
M1 would multiply a fragile decoder by four.

### 2.2 The port model

`PortConfig.TypeSettings` is a polymorphic `IPortTypeSettings` with three derivations — `AprsIsSettings`
(`"aprs-is"`), `KissSettings` (`"kiss"`), `AfskSettings` (`"afsk"`) — persisted flattened by
`Data/Mappers/PortRecordMapper.cs` into per-type rows, with defensive clamping (`ClampNonNegative`,
`ClampPersist`), unknown-PTT-mode fallback and `ReportUnusable(...)` when a stored port cannot be
interpreted at all.

`AfskSettings` holds exactly five values: `PttMode`, `TxDelayMs`, `TxTailMs`, `SlotTimeMs`, `Persist`.
There is no mode, baud, tone pair, deviation or tuning field.

`IAprsModem` has no capability query. Nothing in the system can ask a port what it supports, so no UI
can hide an impossible choice.

### 2.3 Audio and PTT — the blocking constraint

`IAudioStreamService`, `IAudioPlaybackService` and `IPttService` are registered **once, process-wide**
in `Factories/ServiceProviderFactory.cs` (`NoOp*` in core; Android replaces them with
`AudioStreamService`, `AudioPlaybackService`, `PttService`). `ModemFactory.CreateAfskModem` injects
those same singletons into every `AfskModem`.

Consequences today:

- Two AFSK ports cannot coexist; they fight over one capture device.
- There is nowhere to plug in per-port audio: a networked IC-705, a USB interface, or a second
  soundcard.
- `PttService` keys the transmitter by toggling Android's speaker-mic routing. It is not CAT and it is
  not per-radio.
- Both Android implementations hardcode `SampleRate => 44100`.

### 2.4 Everything else

`9600` appears nowhere in production code. There is no G3RUH, no scrambler, no FX.25, no Reed–Solomon,
no CI-V, no network session, no DSP or serial-port package in `Directory.Packages.props`. Test sample
rate is 48000; production is 44100. `AetherAprs.Tests` is xUnit v3 on Microsoft.Testing.Platform;
`AetherAprs.Android.Tests` no longer exists.

### 2.5 What the audit changed

The 2026-12-02 audit found that the layering is sound and the *synchronisation between layers* is not.
Six facts have two owners that can disagree at runtime, and the build can be green while the app holds
two contradictory beliefs:

| Fact | Owners | Worst observed consequence |
|---|---|---|
| Is this port live? | `SessionCoordinator._ports` and `PortSessionManager._slots` | after a fault the UI says "connected" while the transport is dead, and `DigipeatRouter` forwards into it |
| Which permission does this port need, and was it granted? | core policy + four separate Android paths, two of them prompt mechanisms | the Bluetooth prompt path bypasses the serialisation queue and never records a permanent denial |
| Is the keep-alive service running? | core state machine, Android broadcast state, an adapter mirror | one transition is telemetered two or three times |
| What port type is this? | polymorphic settings, `KissTransportKind` enum, `PortRecord.Type` strings, a `typeof` display map, a reverse map from localized text | a fourth port type compiles cleanly, persists `null`, and is named "KISS Port n" |
| What packet kind is this? | packet hierarchy, `PacketTypes` string constants, `PacketRecord.PacketType` column | a row whose owned record is missing becomes `UnknownPacket` silently |
| May this message still change? | `MessageDelivery.IsOpen`, four hand-written SQL predicates, `StoredMessage.IsCancelable` | the UI offers a cancel the store refuses |

The audit also found that the test suite cannot see this class of defect: it has 3431 tests at the
*owner* altitude (one type, everything else faked) and none at the *seam* altitude (both real owners,
question is their agreement). `PortServiceTransportFaultTests` constructs both session owners and
asserts only the event payload — which is why the "connected but dead" bug passes today.

Full detail: `docs/audits/deslop-ledger.md`.

Snapshot as of commit b12d70d; see §5 for current execution state.

### 2.6 Why this changes the order

Phase 0 exists because four later milestones would otherwise be done twice, or done wrong:

| Later work | Without the foundation |
|---|---|
| M2 renames `AfskSettings` → `SoundcardSettings` | the rename is a change to a *string* another mapper switches on; with `T-009` first it is one enum member |
| M2 and M6 add session kinds | they inherit a lifecycle with two owners; with `T-001`–`T-004` first they inherit one |
| M6 adds port type `"icom"` | `PortRecordMapper`'s `default` arm sets `record.Type = null`; a fourth port type persists `null` |
| M7 adds USB permission handling | it becomes a *fifth* permission path; with `T-005`–`T-008` first there is one |
| M1 adds `ModemProfile` carrying baud and frequencies | it would be another primitive-obsessed record; with `T-012` first it carries `BaudRate` and `Frequency` |

Phase 0 is therefore not a detour. It is the cheapest way to do M1–M7 once.

---

## 3. Constraints that cannot be traded

Restated because every task below is shaped by them. Sources: `AGENTS.md`, `README.md`, and the
architecture suite in `AetherAprs.Tests/Architecture/`.

| Constraint | Practical effect on this roadmap |
|---|---|
| Architecture tests scan the **source text** of `AetherAprs/` and `AetherAprs.Android/` | New types must not name `AppDbContext`, `Dispatcher.UIThread`, `IForegroundService`, Avalonia types, or `ObservableCollection` in the wrong folder. `ArchitectureBaseline.Entries` stays empty; violations get fixed, never baselined. |
| `A004`/`A005` | Modems are constructed and held only by `ModemFactory` and `PortSessionManager`. The Icom session must be created through the factory, not by a ViewModel or a page. |
| `A007` | `Channel.CreateBounded` only in files that own the consumer and the drop policy. The per-port DSP ring buffer lands with its consumer (ADR-0011). |
| `A008` | Hold a keep-alive **reason**; feature code never names `IForegroundService`. Network-audio ports need a new reason (ADR-0025). |
| `A009` | Settings documents are bind-only; everything else reads the immutable snapshot. |
| `A010`–`A012` | Startup steps, `BuildServiceProvider` and static lookups live only in `Factories/` (and `DesignData.cs`). |
| `A019` | Manifest must declare foreground-service and notification permissions. Audio capture and the Icom session both need this. |
| `A020`–`A030` | Added by Phase 0. Port-type literals, dictionaries as models, reflection dispatch, swallowed exceptions, file size, the activity locator, `RequestPermissions(`, `async void` in services, sync-over-async, raw page scrollers and page-local converters. See §5.1 for the exact table. |
| `DependencyDirectionTests` | No Avalonia/ViewModel/`ObservableCollection` names in `Configuration/`, `Data/`, `Models/`, `Services/` (except `Services/UI/`). Mode profiles and capability records are plain data, no UI types. |
| Localization | All user-facing text via `{loc:Loc Key}` or `Strings.Get`/`Strings.Format`; every new key in `Strings.resx` **and** all seven translations with identical key sets and format arguments, or `StringsResourceTests` fails. |
| REUSE | Every new file carries an SPDX header; markdown gets `CC-BY-SA-4.0`, code gets `GPL-3.0-or-later`. `pre-commit run reuse-lint-file --all-files` is the gate. |
| One type per file | A renamed type must move with its file, because the baseline keys on the file name. |
| 0 warnings | `TreatWarningsAsErrors`; analyzer level pinned at `11.0-Recommended`. |
| Android 13 (API 33)+ | No API floor to design around; `AudioDeviceInfo`, `SetPreferredDevice`, `UsbManager` and foreground-service types are all available. |
| ADR corpus | A new ADR needs the six MADR sections in order, a dated status, a roadmap index row whose title matches the file's heading, and a bumped `Decisions` count. `AdrCorpusTests` enforces all of it. **Do not cite an ADR number before its file exists** — a dangling citation fails the suite. |

---

## 4. Design stance

Ten principles. When a design question is not answered by a task or an ADR, these decide it.

1. **One DSP stack, many device backends.** A soundcard, a USB interface and an IC-705 all produce
   float samples and consume float samples. They differ in where the samples come from and how the
   transmitter is keyed — not in how bits become tones. Duplicating the modem per transport is the
   failure mode this principle forbids.

2. **Modes are data, not branches.** After M1 there is no `const` baud rate anywhere in the modem.
   A mode is a profile value: baud, tone pair, deviation, scrambler, detector. M4 and M5 are then
   mostly new profile rows and new detector parameters, not new code paths.

3. **Declare, do not probe.** The app does not try to measure what an audio channel can carry. If
   the operator selects 9600 on a channel that cannot carry it, that is visible in the statistics
   and the bits fail — the app does not silently forbid it, and does not silently pretend it works.
   The one hard gate is minimum sample rate (ADR-0017, and cf. ADR-0019).

4. **Every mode is honest about its floor.** A port row says what it can do; the settings page
   offers only that. `IAprsModem` grows a capability query (ADR-0005) so the UI has a fact to render
   instead of a guess.

5. **Nothing is verified by absence of an error.** A decoder is finished when a measured error rate
   says so, on a defined channel model, with the thresholds written down before the code exists
   (§9).

6. **Reversibility over elegance.** Transmit-side changes default off; changes to persisted data get
   a migration and a documented fallback; a mode that turns out not to work is disabled by a
   default, not removed.

7. **The radio is a port, not a mode.** The IC-705 is its own port type (ADR-0020) because it brings
   audio, keying and control together. It reuses the modem and the mode profiles rather than
   inventing a parallel path.

8. **One fact, one owner.** Every fact has exactly one writer; every other consumer receives a
   projection of that writer's value. Two components may never derive the same fact independently.
   This is the principle Phase 0 exists to establish, and the one a new milestone must not break.

9. **Types over strings.** A value that can only be one of a known set is an enum or a sealed
   hierarchy. Strings for closed sets survive only in the one mapper that translates to and from
   storage. A primitive carrying domain meaning is a validated value object.

10. **Delete, never deprecate.** When a concept has one authoritative home, the other one is deleted
    in the same change. There is no external consumer of this library.

---

## 5. The task list

121 tasks in nine phases. Ordered by dependency. Each phase leaves the product releasable, and no
phase leaves the product worse.

Every task's full specification lives in its phase file. This section is the index: use it to find the
next task, then open the phase file to execute it.

| Phase | Tasks | File | What it establishes | Size |
|---|---|---|---|---|
| 0 | T-001 … T-014 | [phase-0-foundation.md](roadmap/phase-0-foundation.md) | One owner per fact; the typed closed sets; the seam test harness; the enforcement rules | L |
| 1 (M1) | T-015 … T-027 | [phase-1-m1-receiver-robustness.md](roadmap/phase-1-m1-receiver-robustness.md) | Receiver robustness: profile, DPLL, filters, AFC, capabilities, statistics | L |
| 2 (M2) | T-028 … T-037 | [phase-2-m2-soundcard-and-per-port-audio.md](roadmap/phase-2-m2-soundcard-and-per-port-audio.md) | Soundcard mode model and per-port audio | XL |
| 3 (M3) | T-038 … T-044 | [phase-3-m3-fx25.md](roadmap/phase-3-m3-fx25.md) | FX.25 forward error correction | M |
| 4 (M4) | T-045 … T-052 | [phase-4-m4-hf-300-baud.md](roadmap/phase-4-m4-hf-300-baud.md) | 300 baud HF and the tuning indicator | L |
| 5 (M5) | T-053 … T-061 | [phase-5-m5-g3ruh-9600.md](roadmap/phase-5-m5-g3ruh-9600.md) | 9600 baud G3RUH | L |
| 6 (M6) | T-062 … T-078 | [phase-6-m6-icom-network.md](roadmap/phase-6-m6-icom-network.md) | Icom control core and network transport | XL |
| 7 (M7) | T-079 … T-086 | [phase-7-m7-icom-usb.md](roadmap/phase-7-m7-icom-usb.md) | Icom USB transport | L |
| 8 | T-087 … T-121 | [phase-8-cleanup-remainder.md](roadmap/phase-8-cleanup-remainder.md) | The remaining cleanup: packet kind, callsign identity, delivery state, settings, god files, UI, typing tails | L |

```mermaid
graph TD
    P0["Phase 0 Foundation<br/>one owner per fact"] --> M1["M1 Receiver robustness"]
    P0 --> M2["M2 Soundcard + per-port audio"]
    P0 --> P8a["Phase 8a<br/>packet kind, callsign, delivery"]
    M1 --> M2
    M2 --> M3["M3 FX.25"]
    M1 --> M4["M4 HF 300 baud"]
    M2 --> M4
    M2 --> M5["M5 9600 G3RUH"]
    M4 --> M5
    M2 --> M6["M6 Icom network"]
    M6 --> M7["M7 Icom USB"]
    P8a --> P8b["Phase 8b<br/>settings, keep-alive, god files"]
    M3 --> P8b
    M7 --> P8c["Phase 8c<br/>UI and typing tails"]
    P8b --> P8c
    P8c --> End["Roadmap complete"]
```

### 5.1 The verification gate built by Phase 0

`AetherAprs.Tests/Architecture/ArchitectureBoundaryScanner.cs` already expresses a rule as
`(id, description, forbidden symbols, allowed files)`, scanned over production source text with
comments and string literals stripped. T-014 adds these:

| Rule | Forbids | Allowed in |
|---|---|---|
| `A020` | `"aprs-is"`, `"kiss"`, `"afsk"`, `"tcp"`, `"bt-spp"`, `"ble"` | `Data/Mappers/PortRecordMapper.cs` |
| `A021` | `Dictionary<string,` / `IReadOnlyDictionary<string,` in a return or parameter type | serialization edges, named per rule |
| `A022` | `object`, `dynamic`, `Activator.CreateInstance`, `Type.GetType`, `typeof(x) ==` as a behaviour switch | composition root, JSON contexts, mappers, `PortTypeDisplayName` |
| `A023` | `catch (Exception` with neither a rethrow nor a conversion to a domain result | named resilience owners |
| `A024` | production files above a stated line budget | files recorded as legitimately large, with a reason |
| `A025` | `MainActivity.Instance` | one activity accessor |
| `A026` | `RequestPermissions(` | `ActivityPromptHost.Show` only |
| `A027` | `async void` | `Views/` only |
| `A028` | `GetAwaiter().GetResult()` and `.Wait(` | named synchronous boundaries |
| `A029` | `Classes="PageContent"` on a raw `ScrollViewer` | `Views/Components/ScrollablePageContent.axaml` |
| `A030` | a converter declared in a page's `UserControl.Resources` | `App.axaml` |

Each rule is written **before** the task that satisfies it, in the `ArchitectureBoundaryScannerTests`
style (synthetic source in, violation id out), so the test fails first and the rule is proven to bite.

---

## 6. Dependency graph

The phases in order, then the tasks whose dependencies cross a phase boundary.

```mermaid
graph TD
    P0["Phase 0<br/>T-001…T-014<br/>one owner per fact, typed closed sets, seam harness, rules"]
    M1["Phase 1 / M1<br/>T-015…T-027<br/>profile, DPLL, filters, AFC, capabilities"]
    M2["Phase 2 / M2<br/>T-028…T-037<br/>soundcard mode model, per-port audio"]
    M3["Phase 3 / M3<br/>T-038…T-044<br/>FX.25"]
    M4["Phase 4 / M4<br/>T-045…T-052<br/>HF 300 baud, tuning indicator"]
    M5["Phase 5 / M5<br/>T-053…T-061<br/>9600 G3RUH"]
    M6["Phase 6 / M6<br/>T-062…T-078<br/>Icom control core, network"]
    M7["Phase 7 / M7<br/>T-079…T-086<br/>Icom USB"]
    P8["Phase 8<br/>T-087…T-121<br/>remaining cleanup"]

    P0 --> M1
    P0 --> M2
    P0 --> P8
    M1 --> M2
    M2 --> M3
    M1 --> M4
    M2 --> M4
    M2 --> M5
    M4 --> M5
    M2 --> M6
    M6 --> M7
```

**Cross-phase prerequisites.** These are the edges that matter if the phases are ever reordered; each is
a task that exists so a later task does not have to be done twice.

| Later task | Needs | Because |
|---|---|---|
| T-034 (rename to `SoundcardSettings`) | T-009 (`PortType` enum) | otherwise the rename changes a string another mapper switches on |
| T-062 (`Icom` port type) | T-009, T-034, T-001 … T-004 | `PortRecordMapper` default arm, session lifecycle |
| T-082 (USB permission) | T-005 … T-008 | otherwise USB becomes a fifth permission path |
| T-015 (`ModemProfile`) | T-012 (`BaudRate`, `Hertz`) | otherwise the profile is another primitive-obsessed record |
| T-073 (keep-alive reason) | T-067, T-072 | a reason with no session is a leak with no owner |
| T-097 (database writer) | — | the state predicates must exist before the writers move |
| T-098 (settings write path) | T-097 | (see T-097) |
| T-099 (settings graph) | T-097 | (see T-097) |
| T-100 (validation) | T-009, T-099 | (see T-097) |
| T-101 (keep-alive owner) | T-073 | (see T-097) |
| T-102 … T-108 (splits) | every semantic task above | a split is a move; move after reshape |

---

## 7. Cross-cutting concerns

### 7.1 Persistence and migration policy

| Change | Requires |
|---|---|
| New field on an existing port type | Column + EF migration + mapper defensive read |
| New port type | Discriminator on `IPortTypeSettings` + rows + mapper branch + migration |
| Renamed type or property | Migration *and* old value still read (ADR-0006) |
| New `settings.json` value | Binding document + immutable snapshot + compiled default |
| Renamed `settings.json` property | `SettingsSchema.CurrentVersion` bump + `ISettingsMigration` |
| New persisted enum | Explicit numeric values + a mapping test |

Port settings and `settings.json` are different systems. This roadmap touches the port database five times
(M2, M3, M6, M7, and T-034's mode column) and `settings.json` once (T-099). Do not conflate them.

Every migration is reviewed before it is applied. If a generated migration proposes a drop, a rename or a
type change on an existing column, stop and report — that is the condition the deslop contract calls C7.

### 7.2 Capability model

After M1 every port can answer three questions: which modes it supports, what its minimum sample rate is,
and what keying it can do. The UI renders facts. Adding a mode means adding a profile row and a capability
entry, never an `if` in a view model.

### 7.3 Localization

Each task that adds a string adds it to `Strings.resx` **and** every `Strings.*.resx`, with identical key
sets and identical format arguments, or `StringsResourceTests` fails. Plan the translation inside the task,
not at the end of the phase. `locales_config.xml` only changes if a new language is added; none is planned.

### 7.4 Logging and privacy

Structured `ILogger<T>` only. Never log credentials, message text, raw frames, raw setting values or exact
positions. The Icom work adds a temptation to log protocol frames: frame *types* and *lengths* may be
logged, contents may not, and the token handshake logs only success or failure. `T-107` exists partly
because `ConfigurationService` currently logs a raw setting value per key.

### 7.5 Battery, thermals and keep-alive

A 44100 Hz capture loop with a per-port DSP worker and a network audio session is a foreground activity.
Each running port holds a keep-alive **reason** — never `IForegroundService` by name (`A008`). M2 adds a
reason for capture, M6 for a network session. The manifest declares the foreground-service and notification
permissions (`A019`). One transition, one acquire, one release; the reason count is the proof.

### 7.6 Diagnostics

`ModemStatistics` is the single place a user or a maintainer looks when something does not decode: frames
decoded, FCS rejections, FX.25 corrected bytes, estimated carrier offset, symbol confidence, timing error,
dropped sample blocks, negotiated sample rate and channel count, and for Icom sessions the round-trip
latency and keepalive state. It is surfaced in the port detail page and included in the diagnostics export.

### 7.7 Testing at the seam

Three of the bugs this roadmap fixes were invisible to 3431 tests, because every test asserted one owner in
isolation. The suite needs four altitudes, and the second one is new:

| Altitude | What it asserts | Where |
|---|---|---|
| Unit / owner | one type behaves | `AetherAprs.Tests/**` (~3340 tests) |
| **Seam** | **two real owners agree about one fact** | **`AetherAprs.Tests/Seams/`** |
| Composition | the container resolves everything | composition walk (T-013) |
| Static / architecture | a symbol is or is not in the source | `AetherAprs.Tests/Architecture/` (149 tests) |

A seam test obeys four rules: it constructs both real owners and substitutes only **below** the seam; its
assertion is about their agreement, not about an event payload; it never waits on the wall clock (`TestClock`
+ `TestTimeouts.TestTimeout`); and it states its invariant in the file header. `docs/audits/seam-test-strategy.md`
holds the five patterns and the ten invariants to cover.

---

## 8. Out of scope

Deliberately excluded, with the reason, so nobody assumes they are implied.

| Excluded | Why |
|---|---|
| AX.25 connected mode (real sessions, retransmission, windowing) | UI frames are all APRS needs. Connected mode is a second protocol stack and a different product. |
| APRS-IS gating / igate improvements | Orthogonal to the modem and Icom work; would dilute every milestone. |
| Icom models beyond descriptors | The core is model-agnostic (ADR-0021); supporting a radio means writing a descriptor row and testing it, not new architecture. |
| Icom Bluetooth audio | The IC-705 does not do audio over Bluetooth; audio is over the network and USB. |
| Icom Bluetooth remote control | Same reason. Not planned. |
| Legacy Icom `0x80` login | Token auth is primary; legacy is deferred with a named trigger (ADR-0022). |
| Icom scope stream / waterfall | Belongs with a spectrum view; the tuning indicator is deliberate scope (ADR-0016). |
| Custom USB audio stack (isochronous transfers) | Not supportable through public Android APIs; device selection goes through `AudioDeviceInfo` (ADR-0010, ADR-0028). |
| Real off-air capture corpus in the repository | Synthetic vectors only for now; the upgrade path is recorded (ADR-0029). |
| Adaptive FX.25 FEC strength | Not worth the complexity until per-port error statistics exist at scale. |
| RTTY, PSK31, other modes | The architecture will allow them; the roadmap does not promise them. |
| A big-bang refactor of any phase | The slices exist because a cleanup nobody can review is a rewrite nobody reviewed. One task, one commit. |
| Latitude / longitude / speed / course value objects | Deferred from T-012 with a reason: positions travel as the `Geo.Coordinate` package type today, and changing that reaches the map layer and the persisted packet rows. Its own task and its own ADR. |

---

## 9. Verification strategy

### 9.1 Channel model, not just loopback

Every decoder is tested against a defined impairment set: additive white Gaussian noise at a stated SNR in
a stated bandwidth, carrier offset, sample-rate error, optional fading, optional band-limiting. The
thresholds in each phase's acceptance criteria are the contract. `T-022` builds the instrument; every phase
after it uses it.

### 9.2 The M1 bar

The one set of numbers the whole roadmap rests on. They are asserted as tests in `T-023`, not eyeballed:

| Condition | Threshold |
|---|---|
| 1200 baud, 200-frame bursts, 10 dB SNR, 3 kHz noise bandwidth, ±40 Hz offset, ±0.5 % sample-rate error | ≥ 95 % decoded |
| The same at 8 dB SNR | ≥ 80 % decoded |
| 10 000 bursts of noise alone | zero frames with a valid FCS |
| Injected carrier offset, at 20 dB SNR | estimated within 5 Hz RMS |
| Hardcoded mode constants in `Modems/` | none (source-text test, T-025) |

The second row said 6 dB until T-023 measured it. At 6 dB the receiver decoded 38 % of frames, and an ideal
noncoherent detector on the same channel decoded 51 %: 3 kHz of noise at 1200 baud is an `Eb/N0` of 9.98 dB,
where the noncoherent bound is a bit-error rate of 3.4 × 10^-3, so a 140-bit frame survives 62 % of the time.
Reaching 80 % needs either 1.5 dB more signal or a coherent detector, which is a different receiver. The bar
was moved to where it can judge the milestone; the measured numbers live in T-023 and the closing of the ~2 dB
the receiver is short of the noncoherent bound is the follow-up at the end of the phase-1 file.

### 9.3 Golden vectors, committed

Synthesised modulator output for known bit patterns, HDLC framing vectors, CRC vectors, FX.25 parity vectors
and scrambler sequences. Deterministic, small, no licensing questions. Real captures are deferred (ADR-0029)
with a documented procedure for adding them.

### 9.4 Mock radio

A test double speaking the Icom token handshake, CI-V echo and audio loopback over loopback UDP, so M6 is
testable with no hardware and in CI. It is built in `T-075` and used by every protocol test after it.

### 9.5 Source-text tests

Where a rule is architectural rather than behavioural — no `const` baud rate, no serial class outside the
link, no modem construction outside the factory, no port-type literal outside the mapper — the test scans
the production source, exactly as the existing architecture suite does. `T-014` adds eleven such rules;
`A024`'s allowance list shrinks to empty as the splits land.

### 9.6 What a green build does not prove

`VersionScriptTests` and `SbomTests` self-skip without `bash` and `python3`. A green local run is not proof
that the release scripts ran. Say so when reporting a gate.

---

## 10. ADR index

| ADR | Title | Milestone |
|---|---|---|
| [0001](adr/0001-adopt-madr-format.md) | Adopt MADR-format ADRs in `docs/adr/` | — |
| [0002](adr/0002-symbol-timing-recovery-with-dpll.md) | Symbol timing recovery with a digital PLL | M1 |
| [0003](adr/0003-band-pass-filtering-and-correlator.md) | Band-pass pre-filtering and correlator design | M1 |
| [0004](adr/0004-carrier-offset-estimation.md) | Carrier offset estimation and correction | M1, M4 |
| [0005](adr/0005-modem-capability-query.md) | Capability query on `IAprsModem` | M1 |
| [0006](adr/0006-rename-afsk-settings-to-soundcard-settings.md) | Rename `AfskSettings` to `SoundcardSettings` | M2 |
| [0007](adr/0007-mode-profile-as-data.md) | Mode profile as data, one soundcard port type | M1, M2 |
| [0008](adr/0008-per-port-audio-sessions.md) | Per-port audio sessions replace global singletons | M2 |
| [0009](adr/0009-exclusive-audio-device-lease.md) | Exclusive lease per audio device | M2 |
| [0010](adr/0010-audio-device-enumeration.md) | Audio device enumeration through `AudioDeviceInfo` | M2 |
| [0011](adr/0011-per-port-dsp-worker.md) | Per-port DSP worker with a bounded sample ring | M2 |
| [0012](adr/0012-per-port-ptt-keyer.md) | Per-port PTT keyer replaces the global PTT service | M2 |
| [0013](adr/0013-fx25-receive-at-hdlc-boundary.md) | FX.25 receive always on, at the HDLC/AX.25 boundary | M3 |
| [0014](adr/0014-fx25-transmit-opt-in.md) | FX.25 transmit opt-in; KISS excluded | M3 |
| [0015](adr/0015-hf300-discriminator-detector.md) | HF 300 profile and discriminator detector | M4 |
| [0016](adr/0016-tuning-indicator-ui.md) | Numeric offset and two-axis tuning indicator | M4 |
| [0017](adr/0017-minimum-sample-rate-per-mode.md) | Minimum sample rate per mode | M2, M5 |
| [0018](adr/0018-g3ruh-9600-baseband-fsk.md) | 9600 G3RUH as scrambled baseband FSK | M5 |
| [0019](adr/0019-declare-do-not-probe.md) | Declare, do not probe — no channel capability detection | M5 |
| [0020](adr/0020-icom-network-as-port-type.md) | Icom network link as its own port type reusing the modem | M6 |
| [0021](adr/0021-icom-control-core-descriptors.md) | Icom control core with per-model descriptors | M6 |
| [0022](adr/0022-icom-token-authentication.md) | Icom token authentication first, legacy login deferred | M6 |
| [0023](adr/0023-icom-network-discovery-and-topology.md) | Icom network discovery, and one transport for LAN and WAN | M6 |
| [0024](adr/0024-icom-credential-storage.md) | Icom credentials through `ISecretProtector` | M6 |
| [0025](adr/0025-network-audio-keepalive.md) | Foreground keep-alive reason for network audio ports | M6 |
| [0026](adr/0026-9600-over-network-unverified.md) | 9600 over Icom network audio is unverified until measured | M6 |
| [0027](adr/0027-icom-usb-civ-transport.md) | USB CI-V transport sharing the CI-V codec | M7 |
| [0028](adr/0028-usb-audio-via-os-devices.md) | USB audio only through OS device selection | M7 |
| [0029](adr/0029-synthetic-verification-corpus.md) | Synthetic golden vectors now, off-air corpus later | All |
| [0030](adr/0030-size-classes-not-dates.md) | Size classes and falsification, not dates | - |
| [0031](adr/0031-session-liveness-has-one-owner.md) | Session liveness has one owner | - |
| [0032](adr/0032-one-permission-prompt-path.md) | One permission prompt path | - |
| [0033](adr/0033-port-type-is-an-enum.md) | Port type is an enum with explicit values | - |
| [0034](adr/0034-domain-quantities-are-value-objects.md) | Domain quantities are value objects with TryCreate | — |
| [0035](adr/0035-adopt-nwaves-for-dsp.md) | Adopt NWaves for the modem's DSP primitives | M1 |
| [0036](adr/0036-verify-the-release-artifact-on-both-altitudes.md) | Verify the release artifact at two altitudes | — |
| [0037](adr/0037-ask-every-permission-at-launch.md) | Ask every permission at launch | — |
| [0038](adr/0038-the-launch-burst-waits-for-a-window.md) | The launch burst waits for a window | — |

## 11. Decisions this roadmap will add

Each of these tasks makes a decision that is expensive to reverse, so each lands with a new ADR written in
the same commit, following ADR-0001's MADR format, with an index row above and the `Decisions` count bumped.

**Do not write an ADR number into any document before its file exists** — a citation of a missing ADR fails
`AdrCorpusTests`. Take the next free number at the moment you write the file.

### Decisions already recorded (Phase 0, implemented)

| ADR | Task | Decision | Status |
|---|---|---|---|
| [0031](adr/0031-session-liveness-has-one-owner.md) | T-004 | Session liveness has one owner: the manager writes, the coordinator is told | Accepted |
| [0032](adr/0032-one-permission-prompt-path.md) | T-006 | One permission prompt path through one queue | Accepted |
| [0033](adr/0033-port-type-is-an-enum.md) | T-009 | Port type is an enum with explicit persisted values | Accepted |
| [0034](adr/0034-domain-quantities-are-value-objects.md) | T-012 | Domain quantities are value objects with `TryCreate` | Accepted |
| [0035](adr/0035-adopt-nwaves-for-dsp.md) | T-017, T-018 | Adopt NWaves for the modem's DSP primitives | Accepted — 2026-12-02 |

### Decisions pending implementation

| Task | Decision to record | The alternatives that lose |
|---|---|---|
| T-087 | Packet kind is an enum with explicit persisted values | keep the string column as the identity; a `PacketKind` string enum |
| T-090 | Callsign identity: station vs address, both case-insensitive | one comparer that ignores SSID; one that keeps it; compare `Text` |
| T-093 | Delivery state transitions have one owner | keep the store's guards and the service's guesses; make the store a dumb writer |
| T-097 | One serialized write path to SQLite | keep two channels; one channel with a second lock |
| T-099 | One settings document, no mirror graph | keep the mirrors and add a test; generate the snapshot from the document at build time |

---

## 12. Risk register

| Risk | Where | Severity | Mitigation | Trigger to act |
|---|---|---|---|---|
| Phase 0 delays the visible feature work | Phase 0 | Medium | It is 14 tasks; every one closes a finding that would otherwise be redone in M2, M6 or M7. If the delay is unacceptable, the minimum subset is T-001, T-002, T-009, T-012 — but M7's permission work then waits | Any milestone starting before its cross-phase prerequisite in §6 |
| DPLL cannot meet the 1200 acceptance bar | M1 | High | Fallback to the discriminator detector (ADR-0015) | M1 acceptance fails |
| Android device binding silently falls back to the built-in mic | M2 | High | Report the actually-bound device; acceptance test (T-036) | Reported device ≠ requested |
| Per-port audio refactor destabilises port sessions | M2 | Medium | Land in the ten slices of Phase 2, green between each | Any session regression in `AetherAprs.Tests` |
| 9600 cannot work through available audio paths | M5 | High | Honest UI, wideband interface requirement, diagnosable stats | Loopback passes, hardware fails |
| Icom protocol details differ by firmware | M6 | Very high | Descriptor table, mock radio, measured-from-hardware notebook | Any field that cannot be confirmed on the radio |
| Icom network audio cannot carry APRS audio | M6 | High | Measure with the 9600/1200 loopback procedure (ADR-0026) | Measured frame error rate unusable |
| Token handshake undocumented in part | M6 | High | Legacy login as the fallback (ADR-0022) | Handshake cannot be completed |
| A seam regression is invisible to the suite | All | Medium | `T-013`'s seam altitude, plus the mutation check: revert a fix, the seam test must fail | A fix that no new test fails without |
| An exhaustive switch gains a `default` arm to make a build green | All | High | `A022`/`T6` rules and code review; the `default` must throw or not exist | Any `default:` returning a value in a closed-set switch |
| Scope creep into AX.25/igate/scope work | All | Medium | §8 is explicit and cited in review | Any PR adding those types |
| Localization drift | All | Low | `StringsResourceTests` blocks it | Build failure |
| ADR corpus drift (stale index title, unbumped count) | All | Low | `AdrCorpusTests` blocks it | Build failure |

---

## 13. Definition of done

### 13.1 Per task

A task is done when all of these hold. Not most of them.

1. The named tests exist, were written before the code, and pass. Where a test had to fail first, the commit
   body says what it asserted and why it failed.
2. `dotnet build AetherAprs.slnx` — zero warnings.
3. `dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --no-build` — green, including `Architecture`.
4. No test deleted, skipped or weakened. Any rewritten test is rewritten in the same commit with the reason.
5. No `[Obsolete]`, no shim, no `#if`. Renamed types moved with their files; namespace matches folder.
6. New files carry REUSE SPDX headers; new user-facing text is in all eight resource files; any new persisted
   enum has explicit values and a mapping test.
7. Any irreversible decision has its ADR, its index row and the bumped `Decisions` count.
8. `docs/audits/deslop-ledger.md` marks each closed ID with the hash, or `Deferred` with a reason.
9. `git status --short` shows only files this task intended to touch. One task, one commit.

### 13.2 Per phase

1. The phase's acceptance criteria are measured and the numbers are recorded — in the commit body, and in
   the relevant ADR's Consequences.
2. The falsification note has been reviewed: does the evidence still support continuing to the next phase?
   If not, say so explicitly rather than continuing quietly.
3. No phase leaves the product worse: the app is releasable after every phase, with the features it had
   before plus whatever the phase added.

### 13.3 Whole roadmap

1. Every phase closed with its measured gate.
2. `docs/audits/deslop-ledger.md` has no open row without a reason.
3. `A024`'s allowance list is empty.
4. `README.md`, `AGENTS.md` and this roadmap describe what exists. A document that overstates is worse than
   one that lags.
5. The roadmap's `Decisions` count matches `docs/adr/`.
