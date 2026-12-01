<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# The deslop prompt

A reusable work order for removing accumulated AI-generated drift from AetherAprs: duplicated
logic, stringly-typed boundaries, god files, speculative abstraction, and helper sprawl. It is
written to be handed to an agent with no memory of the previous cleanup, and to be re-read at the
start of every cleanup slice.

Invoke it with: *"Execute `docs/prompts/deslop.md` for <area>."* The area is optional; with no
area named, Phase A audits everything.

This document is not advice. Every numbered rule is a gate. A slice that violates one is not
finished, no matter how much cleaner the code looks.

---

## 0. The operating contract

These seven rules outrank everything else in this document, including your own judgement about
what would be nicer.

**C1 — Evidence before edit.** You may not change a line until a finding in the ledger names the
file, the line, the symptom, and the rule it breaks. "This feels messy" is not a finding. Findings
are mechanical and checkable by someone who is not you.

**C2 — One concept, one home.** The target end-state is that every concept in this system —
port type, transport kind, packet kind, session state, settings value — has exactly one
authoritative representation and exactly one file that owns its rules. Duplication is not a
formatting problem; it is two homes for one concept, and one of them will drift.

**C3 — Behavior is frozen; shape is not.** Public behavior, persisted schema semantics, wire
formats, resource keys, and log event names do not change. Internal type names, namespaces,
interface boundaries, file layout, and method signatures may change freely. This is the
"aggressive" mandate: you are allowed to delete types, merge services, and rename ports — you are
not allowed to change what the app does.

**C4 — Irreversible decisions get an ADR in the same commit.** If a change would be expensive to
undo — a renamed port type, a replaced abstraction, a changed persisted representation, a new
dependency, a reverse-engineered protocol detail — it needs an ADR under `docs/adr/` written
*before* the code lands, following ADR-0001's MADR format, with a roadmap index row and the
`Decisions` count bumped. The code records *what*; the ADR records *why* and what lost.

**C5 — The tests are the spec, not the obstacle.** If a refactor makes a test fail, the test is
telling you that behavior moved. Read the test, decide which one is wrong, and change that one
deliberately. Never delete, `Skip`, loosen, or `[Fact(Skip=...)]` a test to make a slice green.
Never delete a test because "it tested an implementation detail" unless the replacement test
asserts the same behavior through the new boundary, in the same commit.

**C6 — A slice is small enough to review.** One concept per commit. If the diff touches more than
roughly fifteen files or crosses more than two of `Services/`, `Data/`, `ViewModels/`, `Modems/`,
`Transports/`, `Configuration/`, split it. A cleanup PR nobody can review is a rewrite nobody
reviewed.

**C7 — Stop and ask, do not guess.** Two situations require stopping: (a) the fix requires a
persisted-data migration whose correctness you cannot prove from the code in front of you, and (b)
the ledger contains two findings whose fixes contradict each other. Guessing here produces a
change that passes CI and corrupts a user's database.

---

## 1. The smells this prompt exists to remove

These were read from the current production source, not invented. Each is a class, not an
instance: finding one means searching for its siblings.

### S1 — Stringly-typed discriminators that shadow a real type

`AetherAprs/Data/Mappers/PortRecordMapper.cs` switches on `"aprs-is"`, `"kiss"`, `"afsk"` (around
lines 147, 162, 167) and on `kiss.Transport == "tcp" | "bt-spp" | "ble"` (around lines 212, 217,
226) — while `IPortTypeSettings` already models the same closed set as a polymorphic hierarchy.
Two homes for one concept. A typo in one string is a silent `default` branch; a new port type is
a compile-clean omission in the other.

**Target:** every closed set of values that is switched on, compared, persisted, or sent becomes
an `enum` with explicit numeric values, or a sealed record hierarchy when the cases carry
different data. The string form survives only in one place: the mapper that translates to and
from storage, and it is the only place allowed to contain those literals.

### S2 — God files

Production files over ~600 lines that mix several responsibilities:

| File | Lines | What is tangled inside |
|---|---|---|
| `AetherAprs/Services/Messaging/MessageService.cs` | 1258 | outbox, templates, retry, formatting |
| `AetherAprs/Services/Ports/SessionCoordinator.cs` | 1165 | supervision, backoff, permissions, telemetry |
| `AetherAprs/Modems/Aprs/AprsInfoFieldParser.cs` | 1168 | 23 private static parsers for one field grammar |
| `AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs` | 837 | form state, validation, persistence, transport-specific branching |
| `AetherAprs/Services/UI/ReceivedBeaconsMapLayerService.cs` | 746 | map layers, packet decoding, symbol resolution |
| `AetherAprs/Services/Ports/PortSessionManager.cs` | 703 | session lifecycle, 8 `catch (Exception` sites |
| `AetherAprs/Modems/Aprs/AprsIsModem.cs` | 690 | connect, auth, framing, retry |
| `AetherAprs/Services/Configuration/ConfigurationService.cs` | 621 | 5 `Dictionary<string, …>`, 7 `catch (Exception` |

**Target:** split by responsibility, not by line count. A file is too big when it has more than
one reason to change; a 400-line file with one responsibility is fine and must not be touched.

### S3 — Static helper sprawl instead of a named concept

Private static method counts: `AprsInfoFieldParser` 23, `BeaconConfigValidation` 19,
`AprsInfoFieldSerializer` 18, `SettingsValidation` 15, `PacketQueryService` 14, `AprsIsFilter` 9,
`AprsUnits` 9, `PortRecordMapper` 9, `DigipeatPolicy` 8. Validation logic for one concept is
scattered across several static collections instead of living in one validator type that the
concept owns.

**Target:** validation for a concept lives in that concept's own type (`BeaconConfig.Validate`,
`AfskSettings.TryCreate`) or a single validator class beside it — never as free-floating statics
in whichever file happened to need them first. A static helper with one caller is a method that
has not been moved home yet.

### S4 — Dictionaries used as data models

`Dictionary<string, …>` / `IReadOnlyDictionary<string, …>` appears as a model rather than a cache
in `MbTilesTileSource` (7), `PacketQueryService` (5), `ConfigurationService` (5),
`ReceivedBeaconsMapLayerService` (4), `MessageService` (3), plus the migration documents.

**Target:** a dictionary crossing a method boundary or persisted in a document is a record with
named properties waiting to be written. `Dictionary<string, T>` is legitimate only as an internal
lookup keyed by a genuine identifier, and only inside the type that owns the lookup. A
`Dictionary<string, object>` anywhere is a finding.

### S5 — Swallowed exceptions

`catch (Exception` appears roughly seventy times in `AetherAprs/`, concentrated in
`PortSessionManager` (8), `ConfigurationService` (7), `BeaconTransmissionService` (7),
`SessionCoordinator` (7), `SqliteRuntimeWriter` (7), `MessageService` (5),
`LocationTrackingService` (5).

**Target:** each catch either (a) handles a specific recoverable exception and says what it
recovers from, (b) converts to a domain result type and logs a structured event with the
exception attached, or (c) does not exist. `catch (Exception) { }` and
`catch (Exception ex) { _logger.LogWarning(ex, "...") }` around a call whose failure means the
system is broken are both findings.

### S6 — Service-locator residue and registration sprawl

`IServiceProvider`/`GetRequiredService` appears 17 times outside the composition root, and
`AetherAprs/Factories/ServiceProviderFactory.cs` is 296 lines holding 112 registrations.

**Target:** dependencies arrive through constructors (rule A012 already says this; the residue is
what it missed). The factory may be split into per-area registration modules that the single
composition root calls — the container itself still has exactly one owner.

### S7 — Speculative generality and indirection

An interface with one implementation and one caller, a wrapper that only forwards, a base class
with one subclass, an options object with one field, an extension method used once, a
`Manager`/`Helper`/`Util` type that names a role instead of a concept.

**Target:** delete them. An abstraction earns its existence by having two real implementations or
by marking a boundary the architecture rules name. "It might be useful later" is the slop.

### S8 — Duplicated logic across the core and Android heads

The Android project re-implements permission, transport, and connection logic that also exists in
`AetherAprs/Services/` and `AetherAprs/Transports/`. Recent commits ("give the transport one
permission path and one connect preamble", "give every location and tile decision a single
owner") show this is already the direction; finish it.

**Target:** platform-specific behavior differs only in the adapter at the bottom of the stack. If
the same `if` exists in both projects, one of them is wrong.

---

## 2. The typing law

C# is being used as a dynamically typed language in places. This is the largest single source of
the slop and the hardest to reverse later, so it is stated as law. A slice that violates the law
is not finished.

**T1 — No strings for closed sets.** A `string` that can only hold one of a known set of values is
an `enum` or a sealed hierarchy. This covers: discriminators, transport kinds, port types, PTT
modes, packet kinds, session states, log categories used as filters, and JSON `$type` values.

**T2 — Persisted and transmitted enums get explicit numeric values.** Every `enum` that reaches
the database or the wire declares its members explicitly:

```csharp
public enum PortType
{
    AprsIs = 1,
    Kiss = 2,
    Afsk = 3,
}
```

Reordering members must never change a stored value. Each such enum gets a test asserting the
numeric mapping, so a careless refactor fails the build instead of a user's database.

**T3 — No primitive obsession.** Raw `int`, `double`, `string`, `bool` must not carry a domain
meaning across a method boundary:

| Smell | Replacement |
|---|---|
| `double frequencyHz`, `double baud`, `double latitude` | `readonly record struct Frequency`, `BaudRate`, `Latitude` with validation in a factory |
| `string callsign` | `Callsign` value object with parse + normalization |
| `string path` | `string` only at the IO boundary; otherwise the owning type |
| `int portId` / `string portId` mixed | one `PortId` value object, so the two cannot be confused |
| `bool isEnabled, bool isVisible, bool isReadOnly` as parameters | enum, or separate methods, or a settings record |
| `(double, double)` tuples | named record struct |

A method with two adjacent `string` or two adjacent `bool` parameters is a finding, because the
caller can silently swap them.

**T4 — No stringly-typed maps as models.** `Dictionary<string, string>`, `Dictionary<string,
object>`, and `JsonNode`/`JObject` may exist only at a true serialization edge (the mapper that
reads a legacy file, the JSON context). They may not be returned from a service, passed between
services, or bound to a ViewModel. Convert to a record at the edge.

**T5 — No `object`, `dynamic`, or reflection in feature code.** `object`-typed APIs, `dynamic`,
`Type.GetType`, `Activator.CreateInstance`, and attribute-driven dispatch are permitted only in
the composition root, serialization contexts, and mapper edges, and each use carries a comment
naming why the type system cannot express it. In `Services/`, `ViewModels/`, `Models/`,
`Modems/`, `Transports/`: never.

**T6 — Exhaustive switches over closed sets.** A `switch` over an enum either handles every member
without a `default`, or throws `ArgumentOutOfRangeException` in the `default` arm. A `default` arm
that returns a fallback value silently absorbs the next enum member someone adds. The compiler
should be the thing that reminds you, so prefer switch expressions with all arms listed.

**T7 — Nullability is total.** Nullable reference types stay enabled. `!` (null-forgiving) requires
a justification on the same line or the line above. `?.`/`??` used to hide a state that should be
impossible is a finding: fix the state, not the null. A public API returning `T?` states in its
XML doc when it returns null and why.

**T8 — Parse, don't validate.** A value that has been validated once is passed as a type that
proves it. `TryCreate`/`Create` returning a validated value object beats a `Validate` method every
caller must remember to call, and beats re-checking `if (string.IsNullOrEmpty(callsign))` in four
services.

**T9 — Sealed by default.** Every class that is not designed for inheritance is `sealed`. Every
record is `sealed record` unless it is a hierarchy root. This is already the house style; enforce
it in the files you touch.

**T10 — No boolean flags to select behavior.** A `bool` parameter that switches what a method does
is two methods, or a small enum. `Save(bool notify, bool force)` is a finding.

---

## 3. Phase A — audit and ledger

Do not fix anything in this phase. The output is a document, not a diff.

1. **Read the ground truth first.** `AGENTS.md`, `docs/ROADMAP.md`, the whole of `docs/adr/`, and
   `AetherAprs.Tests/Architecture/` (all 20 files). The architecture tests encode decisions you
   are about to trip over. `ArchitectureBaseline.Entries` is empty and stays empty.

2. **Check for work in flight.** Run `git status --short` and `git log --oneline -20`. If files
   are already modified, those are someone's active work. Do not fold them into a cleanup slice,
   do not revert them, and do not "tidy" them. Note them in the ledger as out of scope.

3. **Measure, do not opine.** Use mechanical detection for every smell. `rg` examples (translate
   to PowerShell where needed):

   ```bash
   rg -n 'case "|== "|!= "' AetherAprs AetherAprs.Android --glob '!**/Migrations/**'
   rg -n 'Dictionary<string,|IReadOnlyDictionary<string,' AetherAprs
   rg -n 'catch \(Exception' AetherAprs
   rg -n 'IServiceProvider|GetRequiredService\(' AetherAprs
   rg -n '\b(bool|string|int|double)\s+\w+\s*,\s*(bool|string|int|double)\s+\w+' AetherAprs
   rg -n 'TODO|HACK|FIXME|Obsolete' AetherAprs AetherAprs.Android
   rg -c 'private static' AetherAprs --glob '*.cs'
   ```

   Then read the biggest files. Line count is a proxy; the finding is "this file has N reasons to
   change", which you must name.

4. **Write the ledger** to `docs/audits/deslop-ledger.md`. One row per finding, no prose padding:

   | Field | Meaning |
   |---|---|
   | ID | `S3-014` — smell class, sequence |
   | Area | `Messaging`, `Ports`, `Data`, `ViewModels`, `Modems`, `Configuration`, `Android` |
   | Evidence | `path:line` plus the exact symbol or one-line snippet |
   | Symptom | What breaks because of it, concretely |
   | Rule | `S1`–`S8`, `T1`–`T10`, or an existing `A0xx` |
   | Blast radius | `S`/`M`/`L`/`XL` per ADR-0030's size classes |
   | Depends on | Other finding IDs that must land first |
   | Slice | Which commit this lands in |

5. **Order the ledger by dependency, not by severity.** A stringly-typed port type must become an
   enum (S1/T1) before the god-file split (S2) can move it around, because the second change is a
   move and the first is a reshape, and doing both at once makes the diff unreviewable. This
   ordering *is* the plan; get it right before writing code.

6. **Propose the enforcement.** For each smell class with more than two findings, name the
   architecture rule or analyzer that will stop it returning (section 5). A cleanup without
   enforcement is a cleanup you will redo in six months.

7. **Stop.** Report the ledger, the proposed slice order, and the enforcement plan. Wait for
   approval before Phase B. This is the only mandatory stop; after it, execute slices without
   asking, unless C7 applies.

---

## 4. Phase B — slice execution

One slice per commit. The loop is identical every time.

**4.1 — Restate the slice.** Write, in the commit message body, the finding IDs it closes and the
invariant it restores. If you cannot state the invariant in one sentence, the slice is too big.

**4.2 — Establish the safety net first.** Before touching production code, confirm the behavior
you are about to preserve is actually asserted. Run the relevant tests and note the count. If the
behavior has no test, write the characterization test *first*, against the current code, and watch
it pass. That test is the proof the refactor is behavior-preserving. It stays in the suite.

**4.3 — Change the shape, in dependency order.**
Bottom-up: value objects and enums first, then the mapper at the edge, then the services, then the
ViewModels, then the views. Every step compiles. No step is "temporarily broken".

**4.4 — Delete, do not deprecate.** When the old type is no longer referenced, delete it. Do not
mark it `[Obsolete]`, do not leave it behind a `#if`, do not leave a forwarding shim "for
compatibility" — there is no external consumer of this class library. Dead code is S7.

**4.5 — Move the file with the type.** One primary type per file, file name equals type name,
namespace equals folder path. A renamed type whose file did not move is a finding in the next
audit.

**4.6 — Verify.**
```powershell
dotnet build AetherAprs.slnx          # 0 warnings; TreatWarningsAsErrors is on
dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --no-build
```
Both green, or the slice is not done. `AetherAprs.Tests/Architecture` green in particular: it
scans source *text*, so it fails on a symbol appearing anywhere, including in a comment you left
explaining why you removed something.

**4.7 — Update the ledger.** Mark the finding closed with the commit hash. A finding you chose not
to fix gets a `Deferred` reason, not silence.

**4.8 — Report.** Two or three lines: what the concept was, where it now lives, what the test
count did. No essay.

### Slice shapes that work

| Slice | Typical size | Example |
|---|---|---|
| Introduce the type | S | `PortType` enum with explicit values + mapping test |
| Move the boundary | M | `PortRecordMapper` reads/writes the enum, strings only inside it |
| Collapse the duplicate | M | Delete `AndroidPermissionService`'s copy of the decision logic |
| Extract the concept | M | `AprsInfoFieldParser`'s 23 statics become one grammar type per field family |
| Split the god | L | `MessageService` → outbox, templates, retry, formatting |
| Enforce | S | Architecture rule `A020` + the test that proves it bites |

### Slice shapes that do not

- "Refactor Services/" — not a slice.
- Renaming for taste with no finding behind it — not a slice.
- Introducing an interface so the class is "testable" when the test already passes — S7, not a fix.
- A single commit that changes a type's name, its namespace, its file, and its persistence
  representation — four decisions, four reviews.
- Reformatting untouched files. The diff noise hides the real change and the formatter is already
  enforced.

---

## 5. Enforcement — make the slop unable to return

This is the part every cleanup prompt forgets, and the reason the cleanup gets undone. A fix
without a gate is a temporary fix.

### 5.1 — Architecture rules

`AetherAprs.Tests/Architecture/ArchitectureBoundaryScanner.cs` already scans production source text
with `ArchitectureRule` (id, description, forbidden symbols, allowed files) and reports violations
keyed by file and symbol. It holds `A001`–`A013` plus the Android rules `A014`–`A019`. Extend it
with rules `A020` and upward, one per smell class you closed:

| Rule | What it forbids | Where it is allowed |
|---|---|---|
| `A020` | Port-type and transport-kind string literals | `Data/Mappers/PortRecordMapper.cs` only |
| `A021` | `Dictionary<string, object>` / `Dictionary<string, string>` as a return or parameter type | serialization edges only |
| `A022` | `object`/`dynamic`/`Activator.CreateInstance` in feature code | composition root, JSON contexts, mappers |
| `A023` | `catch (Exception` without a rethrow or a domain-result conversion | the types that own resilience, listed explicitly |
| `A024` | Production files above a stated line budget | files the ledger records as legitimately large, with a reason |

Write the rule so it fails on the *symbol*, add the test that proves it bites (feed it a synthetic
source, assert the violation), and only then fix the code. If you fix first, the rule has nothing
to prove against and you will write it too loosely.

`ArchitectureBaseline.Entries` stays empty. Never add an entry to make a new violation pass. If an
existing violation must be tolerated for one slice, that is a reason to reorder the slices, not a
reason to open the baseline.

### 5.2 — Analyzers

`Directory.Build.props` pins `AnalysisLevel` to `11.0-Recommended` — do not change it to `latest`;
analyzer drift has turned green builds red before. Instead, raise specific diagnostics in
`.editorconfig` from `suggestion` to `warning` (which is `error` under `TreatWarningsAsErrors`),
one at a time, each in the slice that fixes its violations:

- `CA1002` (no `List<T>` in public API), `CA1008` (enums have a zero value), `CA1027`, `CA1028`
  (enum storage type) — the typing law's mechanical teeth.
- `CA1720` (identifier contains a type name), `CA1721`, `CA1716`.
- `IDE0008` stays off for `var` (house style is explicit types); `IDE0040` stays as is.
- `CA1062` (validate arguments) already warns; it becomes real once value objects replace
  primitives.

Add each with a comment naming the slice that cleared it, so a reader knows it is load-bearing and
not noise.

### 5.3 — Tests as the durable record

Every value object, every persisted enum, and every exhaustive switch gets a test. The mapping
tests are the ones that matter: they are what fails when someone reorders an enum six months from
now, and they cost ten lines.

---

## 6. What "done" means

A slice is done when all of these hold. Not most of them.

- [ ] Findings closed and marked in `docs/audits/deslop-ledger.md` with the commit hash.
- [ ] `dotnet build AetherAprs.slnx` — zero warnings.
- [ ] `dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --no-build` — green, including
      `Architecture`.
- [ ] No test deleted, skipped, or weakened; characterization tests added where behavior had none.
- [ ] No `[Obsolete]`, no dead code, no shim, no `#if` left behind.
- [ ] Renamed types moved with their files; namespace matches folder.
- [ ] New files carry REUSE SPDX headers (`GPL-3.0-or-later` code, `CC-BY-SA-4.0` docs,
      `.license` sidecar for JSON).
- [ ] New user-facing text in `Strings.resx` **and** every `Strings.*.resx` with identical keys and
      format arguments.
- [ ] Any new setting has the binding document, the immutable snapshot, and the compiled default;
      any renamed/retyped persisted property bumped `SettingsSchema.CurrentVersion` and added an
      `ISettingsMigration`.
- [ ] Any irreversible decision has an ADR in the same commit, with the roadmap index row and the
      `Decisions` count updated.
- [ ] The enforcement rule that prevents recurrence is in place and proven by a test.
- [ ] `git status --short` shows only files this slice intended to touch.

---

## 7. The failure modes you are most likely to commit

Read this list before every slice. These are the ways AI agents ruin a cleanup.

1. **Big-bang rewrite.** One commit, forty files, "cleaner". Unreviewable, unverifiable, and the
   reason the previous agent's code needed cleaning in the first place.
2. **Deleting the test that disagrees.** The most common. If the test is wrong, fix the test in
   its own commit with a stated reason. Never in the refactor commit.
3. **Cleanup theater.** Introducing an interface, a factory, and a wrapper around a five-line
   method so the result *looks* architected. Net lines up, clarity down. S7.
4. **Renaming as progress.** `Helper` → `Utility` → `Support` changes nothing. The finding must
   name the concept the type failed to model, and the new name must be that concept.
5. **Over-generalizing.** Building an extensible plugin model for three cases. The fourth case
   does not exist. Two implementations justify an abstraction; one does not.
6. **Fixing the symptom.** `catch (Exception)` → `catch (Exception ex) when (Log(ex))` is not a
   fix. The question is what the caller can do about the failure.
7. **Silent behavior change.** A refactor that "obviously" preserves behavior but changes an
   ordering, a rounding, a default, or an exception type. The characterization test exists to
   catch this; run it.
8. **Touching the baseline.** Adding an `ArchitectureBaseline.Entries` row to get green. The file
   says never; believe it.
9. **Formatting drift.** Reformatting files you did not otherwise change, burying the real diff.
10. **Stopping halfway.** Renaming the enum but leaving the strings in three other files. Half a
    concept migration is worse than none, because now there are three homes.

---

## 8. The report format

After each slice, and at the end of the audit, report in this shape and nothing longer:

```markdown
## Slice <n>: <one-sentence invariant>

Closes: S1-004, T1-011
Changed: PortRecordMapper now the only home for port-type literals; PortType enum added.
Deleted: KissTransportString constants (3 files), PortTypeNameHelper.
Tests: 1284 -> 1291 (7 mapping + characterization tests added). Build clean.
Rule: A020 added, proven by ArchitectureBoundaryScannerTests.
Next: S2-002 (MessageService split) - depends on this slice for the outbox state enum.
```

---

## 9. Quick reference

```powershell
dotnet restore AetherAprs.slnx
dotnet build AetherAprs.slnx
dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --no-build
dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --filter "FullyQualifiedName~AetherAprs.Tests.Architecture"
pre-commit run reuse-lint-file --all-files
```

- Composition root: `AetherAprs/Factories/ServiceProviderFactory.cs` (`ValidateOnBuild`,
  `ValidateScopes` — an unregistered service fails at startup, which is a feature).
- Startup order: `AetherAprs/Factories/StartupStepFactory.cs`. Nothing else declares a step.
- Outbound: `IOutboundBroadcast`. Inbound: `PacketIngestPipeline` → `PacketStorageService`. Reads:
  `PacketQueryService`. Feature code never touches EF.
- ViewModel → View: `ViewLocator.cs` is an explicit switch; a missing entry renders the placeholder.
- Timestamps: `DateTime` UTC, `Kind=Utc` on read; `UtcDateTimeValueConverter` throws on
  `DateTimeKind.Local`. Never query with a `DateTimeOffset`.
