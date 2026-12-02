<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Architectural review — semantics first

A review of what the application *believes*, not of how the code is formatted. Phase A of
`docs/prompts/deslop.md`: findings only, no code changed.

Baseline at the time of writing: `HEAD` = `b12d70d`, working tree clean,
`dotnet build AetherAprs.slnx` → 0 warnings, `dotnet test` → **3431 passed, 0 failed, 0 skipped**.

---

## 1. Verdict

The layering of this application is sound. `ViewModels → services → modems/transports → adapters`,
with the composition root in `Factories/`, is the right shape and the architecture suite already
defends it. The structure is not the problem, which is why the previous cleanup passes made the
code tidier without making the application more trustworthy.

The problem is narrower and worse: **several facts that the application must know are each owned
by two or more places, and nothing keeps those places equal.** A compile-clean, test-green build
can therefore hold two contradictory beliefs about the same fact at the same time, and act on both.

That is the exact failure class behind the "two permission paths" bug that broke Bluetooth. It is
not a historical accident that was fixed. It is still present, and it is present in five other
subsystems with the same shape.

This review identifies the missing invariant, names the three seams where it is violated, draws
what the architecture intends versus what it actually does, and proposes a slice order in which
each step is reviewable on its own.

---

## 2. Why 3431 green tests cannot see this

Every defect in this review is a **disagreement between two owners**. The test suite tests owners,
not seams. Concretely:

- `SessionCoordinator` has tests; `PortSessionManager` has tests; `PortSessionController` has
  tests. There is no test that asks "after a transport fault, do the coordinator and the manager
  agree about whether the port is alive?" — and that is the only question whose answer is wrong.
- `PermissionRequestQueue` has tests proving it serializes prompts. `MainActivity`'s second prompt
  mechanism is not the queue, so no queue test can fail when it bypasses the gate.
- `PortRecordMapper` has round-trip tests for the three port types that exist. A fourth type has
  no test, and the mapper's `default` arm silently persists `Type = null`.

The architecture suite (`AetherAprs.Tests/Architecture/`) is the only layer that can see this
class of defect, because it reasons about *symbols in source* rather than about behaviour. That is
why the enforcement plan in §12 is mostly new architecture rules, not new unit tests. A rule that
makes a second owner impossible to write is stronger than a test that notices two owners disagree.

---

## 3. The thesis: one missing invariant, three seams

The invariant this codebase is missing is stated nowhere and enforced nowhere:

> **No fact may be derived twice. Each fact has exactly one writer; every other consumer receives
> a projection of that writer's value.**

Three seams violate it. The seam matters more than the symptom, because the seam tells you where
the fix belongs and which other findings will fall out with it.

| Seam | The fact | The second derivation |
|---|---|---|
| **Process** — between policy and mechanism | "is this port's transport alive right now?" | the policy layer infers it from a return value instead of reading it |
| **Platform** — between core and Android | "does the operator hold this permission?" / "is the keep-alive service running?" | several adapters and the `Activity` each re-derive it |
| **Persistence** — between the model and storage | "what closed set of values does this field hold?" | the model, the stored string, and a display map are three parallel encodings |

Everything below is one of these three. That is the sense in which the design is intended to make
sense: the layers are right, the direction of information at these three seams is wrong.

---

## 4. The intended architecture

```mermaid
graph TD
    subgraph Presentation
        V["Views (AXAML)"]
        VM["ViewModels"]
    end

    subgraph Policy
        SC["SessionCoordinator<br/>intent, retry, persistence"]
        MS["MessageService / BeaconService<br/>domain policy"]
    end

    subgraph Mechanism
        PSM["PortSessionManager<br/>owns the live session"]
        MOD["Modems"]
        TR["Transports"]
    end

    subgraph Adapters
        AN["Android activity / service / Bluetooth"]
        AU["Audio, storage, tile adapters"]
    end

    DATA[("SQLite + settings files")]

    V --> VM
    VM --> SC
    VM --> MS
    SC --> PSM
    MS --> PSM
    PSM --> MOD
    PSM --> TR
    MOD --> AU
    TR --> AN
    SC --> DATA
    MS --> DATA
```

The rule that makes this work, and the one that is currently broken:

- **Intent travels down** — commands: start, stop, send, retry.
- **Facts travel up** — and they must travel as *the owner's value*, never as "the call returned, so
  it must have worked".

`SessionCoordinator` is doing both. It decides intent *and* keeps a second copy of the answer.

---

## 5. Seam 1 — process state: two owners of "is it running"

### 5.1 What exists

`Services/Ports/SessionCoordinator.cs` (1333 lines) and `Services/Ports/PortSessionManager.cs`
(703 lines) both claim lifecycle ownership in their own doc comments. Both maintain an independent
registry of running ports:

```mermaid
graph LR
    subgraph SC["SessionCoordinator (policy)"]
        S1["_ports : port → PortSessionStatus"]
        S2["PortSessionState machine<br/>Connecting / Connected / Degraded / …"]
    end

    subgraph PSM["PortSessionManager (mechanism)"]
        P1["_slots : port → SessionSlot"]
        P2["slot.Session is not null"]
    end

    CALL["start / reconnect"] --> PSM
    PSM -- "the call returned without throwing" --> SC
    SC --> S1
    PSM --> P1

    S1 --> UI["PortsViewModel<br/>'connected' badge"]
    P1 --> DR["DigipeatRouter<br/>'is this a live forward target?'"]
```

`PortService` holds both (`PortService.cs:41-42`). The seam between them,
`ISessionPortController` → `PortSessionController`, forwards 1:1 and carries no fact of its own.

So there are two answers to one question, consumed by two different features, with no invariant
tying them together.

### 5.2 The divergence, end to end

This is not theoretical. It is the current code path.

```mermaid
sequenceDiagram
    participant T as Transport
    participant PSM as PortSessionManager
    participant SC as SessionCoordinator
    participant UI as PortsViewModel

    T-->>PSM: receive error
    PSM->>PSM: RaiseTransportFault()
    Note over PSM: logs + raises event,<br/>slot.Session is NOT detached
    PSM->>SC: TransportFaulted
    SC->>SC: state := Degraded
    SC->>PSM: StartAsync (reconnect)
    PSM-->>SC: AlreadyRunning
    Note over PSM: short-circuits at PSM:141-147,<br/>no transport opened
    SC->>SC: TryFire(Connected)
    SC-->>UI: State = Connected
    Note over T,UI: the transport is dead.<br/>the UI says connected.
```

The evidence, in order:

1. `SessionCoordinator.ReportPortFaultAsync` (`SC:719-757`) marks the port `Degraded` and then starts
   a reconnect (`SC:743-754`).
2. `PortSessionManager.StartAsync` sees `slot.Session is not null` and returns
   `PortSessionStartResult.AlreadyRunning` (`PSM:141-147`).
3. `IPortSessionManager.IsRunning` treats `AlreadyRunning` as running (`IPSessionManager:65`), so
   `PortSessionController.ConnectAsync` returns normally (`PortSessionController.cs:49-52`).
4. `ReconnectLoopAsync` therefore fires `PortSessionTrigger.Connected` (`SC:944-952`).
5. Nothing anywhere detached the session: `RaiseTransportFault` (`PSM:643-655`) only logs and
   invokes the event.

Two consequences follow immediately, and both are user-visible:

- **The port is dead but shown alive.** The badge says connected; sends will fail; the operator has
  no reason to retry.
- **`DigipeatRouter` forwards into it.** It deliberately trusts the manager
  (`DigipeatRouter.cs:226-234`, "Session ownership lives in the manager, so ask it rather than
  inspecting state") and the manager still says running — so packets are routed to a dead socket.

A third consequence is subtler and worse for diagnosis: `PortSessionStartResult` **conflates a
request outcome with a liveness fact**. `AlreadyRunning` is not a state the port is in; it is a
refusal to do the work. Because `IsRunning` folds it into "running", the refusal is
indistinguishable from success at every call site.

### 5.3 The same seam, smaller

Once you know to look for it, the same shape repeats inside the pair:

| One fact | Two homes |
|---|---|
| which ports are running | `SC._ports` (`SC:200`) and `PSM._slots` (`PSM:36`) |
| how many times a port has failed | `SessionCoordinator.retryCount` (`SC:926`), persisted; `SessionSlot.FailedAttempts` (`PSM:780`), fed to the transport |
| whether a port is stopping | `PortSessionState` enum machine (`SC:28-34`) and `slot.Closing` + `_disposeState` + `slot.Session is not null` (`PSM:44,477,82`) |
| the per-port serialization point | `SC._gate` + `_supervisions` (`SC:199`) and per-slot `SemaphoreSlim Gate` (`PSM:765`) |
| the teardown deadline | `SC:185` (10 s) and `PortService.cs:398` (10 s literal) |
| the first-attempt wait | `PSM:29` `DefaultSendDrainTimeout` and `PortService.cs:60` `FirstAttemptWait` |
| "stop all ports" | `SC.StopCoreAsync` (`SC:783-892`) and `PSM.StopAllAsync` (`PSM:181-197`), same result type, same swallow-and-continue shape |
| one-shot connect state | `ConnectOnceAsync` returns a synthesized `PortSessionStatus` (`SC:445-470`) and writes nothing to `_ports` |

The last row is the one that lets the two registries drift from a *normal* action, not just a fault:
`ConnectOnceAsync` says `Connected` to its caller while `FindStatus` still says `Stopped`, because
`ApplyObservation` preserves the previous state (`SC:1052`).

### 5.4 What the target looks like

Mechanism owns liveness. Policy owns intent. Only one of them writes.

```mermaid
graph TD
    UI["PortsViewModel"]
    SC["SessionCoordinator<br/>desired state + retry policy + persistence"]
    PSM["PortSessionManager<br/>actual state — the only writer"]
    T["Transport"]

    UI -- "enable / disable" --> SC
    SC -- "StartAsync / StopAsync (intent)" --> PSM
    PSM -- "Started / Faulted+detached / Stopped (facts)" --> SC
    PSM --> T
    SC -- "projection: SessionStatus" --> UI
    PSM -- "projection: IsLive" --> DR["DigipeatRouter"]
```

The three changes that produce this:

1. A fault **detaches** the session before the event is raised. `slot.Session = null` is the single
   write that makes `IsLive` false; the event then carries the fact.
2. `PortSessionStartResult` splits into `PortSessionStartOutcome`
   (`Started | AlreadyRunning | Cancelled | Failed`) and the caller reads liveness from the manager's
   projection, not from the outcome. "Already running" stops being a synonym for success.
3. `SessionCoordinator` may only move its state machine on a fact it received. `ReconnectLoopAsync`
   fires `Connected` only when the manager reported `Started`.

After that, `ConnectOnceAsync`'s synthesized status is the only remaining thing to reconcile, and it
is a one-line change once the fact is readable.

Blast radius: **L** — two subsystems, no persisted schema change, but acceptance criteria that can
fail (a fault must reach `Degraded` and *stay* degraded until a transport actually opens).

---

## 6. Seam 2 — platform state: the permission question has four answers

This is the seam the operator remembers, so it gets the detail.

### 6.1 What exists

Core decides *which* permission a port needs (`Services/Platform/PortPermissions.cs:25-47`). Android
decides *how* to get it. That split is correct. What is not correct is that "how" is implemented by
two independent prompt mechanisms, three outcome classifiers and seven grant readers.

```mermaid
graph TD
    subgraph Core
        PSP["PortStartupPermissions"]
        IPS["IPermissionService.RequestAsync"]
    end

    subgraph Android
        APS["AndroidPermissionService"]
        POL["PermissionRequestPolicy.Evaluate<br/>denied vs permanently denied"]
        Q["PermissionRequestQueue<br/>SemaphoreSlim gate"]
        HOST["ActivityPromptHost.Show"]
        EVW["RequestPermissionsAndWaitAsync<br/>TCS + 30 s timeout"]
        SEV["static event MainActivity.OnPermissionResult"]
        APS2["MainActivity.Request*PermissionAsync<br/>own grant read + own rationale read"]
        BPH["BluetoothPermissionHelper"]
        BPD["BluetoothPermissionDecision.Classify"]
    end

    PSP --> IPS --> APS
    APS --> POL
    APS --> Q
    APS -.->|Location, BackgroundLocation| EVW
    Q --> HOST
    HOST --> RP1["RequestPermissions(...) — MainActivity:762"]
    EVW --> SEV
    EVW --> RP2["RequestPermissions(...) — MainActivity:526"]

    CONN["BluetoothKissPreamble"] --> BPH
    BPH --> BPD
    BPH --> Q
    BPH --> APS2

    classDef dup fill:#ffe6e6,stroke:#c00;
    class EVW,SEV,BPH,BPD,APS2 dup;
```

Two things are true at once here, and the operator has already paid for both.

**The queue's invariant is bypassed by the second mechanism.** `PermissionRequestQueue` documents it
plainly (`PermissionRequestQueue.cs:18-28`): the platform shows one dialog at a time and answers on
a global callback, so overlapping prompts let one answer settle the wrong waiter; therefore requests
are serialized behind a gate. But `RequestPermissionsAndWaitAsync` (`MainActivity.cs:500-535`) calls
`RequestPermissions` directly, outside that gate, and completes through a **static** multicast event
on the `Activity` class (`MainActivity.cs:90`), with its own independent 30-second timeout
(`MainActivity.cs:503-508`) alongside the queue caller's own 30-second timeout
(`MainActivity.cs:192`).

The comment that authorizes this is in the code:
`"Location has its own prompt pair and result codes, so it keeps its existing path instead of
joining the queue"` (`AndroidPermissionService.cs:224-225`). That is a documented exemption from the
one invariant that prevents the race the queue exists to prevent.

**Bluetooth has a second decision function.** The connector reaches the prompt through
`BluetoothKissPreamble` → `BluetoothPermissionHelper.EnsurePermissionAsync`
(`AetherAprs.Android/Services/Bluetooth/BluetoothPermissionHelper.cs:64-108`), which:

- asks "granted?" with its own check (`:41-46`) instead of `IPermissionService.Read`,
- asks "should we prompt?" with its own rationale test inside `MainActivity` (`:149-150`),
- classifies the answer with `BluetoothPermissionDecision.Classify` (`:51-63`) instead of
  `PermissionRequestPolicy.Evaluate`,
- returns a **thrown exception** (`TimeoutException` `:104`, `UnauthorizedAccessException` `:106`)
  instead of a `PermissionRequestResult`,
- and therefore never records `_promptedKinds` (`AndroidPermissionService.cs:28,73`) and never
  reports to `IPermissionAttentionReporter`.

The result is that one permission has two truths. A permanent Bluetooth denial discovered on the
connector path is never recorded as permanent, so the next startup prompt presents it as a fresh
denial; and the reason the operator sees is an exception message, not the attention report every
other permission produces.

The file's own doc comment claims "the same path every other permission uses"
(`BluetoothPermissionHelper.cs:25-29`). The prompt transport is shared; the *decision* is not. That
gap between the comment and the code is precisely how this bug survived review the first time.

### 6.2 The grant read is written seven times

| Where | What it answers |
|---|---|
| `AndroidPermissionService.Read(kind)` `:144-157` | the canonical switch |
| `BluetoothPermissionHelper.HasBluetoothPermissions()` `:41-46` | Bluetooth again |
| `MainActivity.RequestNotificationPermissionAsync` `:105-108` | Notifications again |
| `MainActivity.RequestBluetoothPermissionAsync` `:135-142` | Bluetooth a third time |
| `MainActivity.RequestAudioPermissionAsync` `:169-172` | Audio again |
| `MainActivity.RequestLocationPermissionsAsync` `:417-424` | Location, with the fine-or-coarse OR rule |
| `MainActivity.RequestBackgroundLocationPermissionAsync` `:464-473` | Background location, plus a precondition |

The rationale read is written five times (`AndroidPermissionService.HasRationale:230-243`,
`MainActivity:115`, `:149-150`, `:431-432`, `:478-479`), and the location OR-rule appears three
times. `PermissionKind → AndroidPermission` ends in a catch-all that returns `BackgroundLocation`
(`MainActivity.cs:734-741`), so a new kind is silently telemetered as the wrong permission.

### 6.3 The foreground service has the same shape

`KeepAliveService` owns the state machine in core (`KeepAliveService.cs:37-38,266-286`); the Android
service publishes its own string-broadcast state (`AndroidForegroundService.cs:59-63,451-457`); the
adapter recomputes `_isRunning` / `_startRequested` from those broadcasts
(`AndroidForegroundService.cs:502-504,644-666`). One transition is telemetered two or three times
(start requested at `:555` and `:84`; started at `:292` and `:659`; stopped at `:100`, `:640`,
`:664`), and `ForegroundServiceType.None means ConnectedDevice` is implemented twice (`:519-521`,
`:411-413`) against the contract stated in `IForegroundService.cs:18-23`.

### 6.4 What the target looks like

One gateway, one queue, one result type, one place that calls the platform.

```mermaid
graph TD
    C["Callers:<br/>startup burst, port enable, Bluetooth connector"] --> IPS["IPermissionService.RequestAsync(kind)"]
    IPS --> GW["AndroidPermissionGateway<br/>the only adapter that touches Activity"]
    GW --> READ["Read(kind) — one grant switch"]
    GW --> POL["PermissionRequestPolicy.Evaluate"]
    GW --> QUEUE["PermissionRequestQueue<br/>the only serialization point"]
    QUEUE --> HOST["ActivityPromptHost.Show(kind, requestId)"]
    HOST --> PERM["RequestPermissions(...) — one call site"]
    GW --> TRACK["_promptedKinds + PermissionGrantTracker"]
    IPS --> RESULT["PermissionRequestResult"]
    RESULT --> ATT["IPermissionAttentionReporter"]
```

The moves that produce it, in dependency order:

1. `PermissionKind` gains the request shape it needs — `Permissions[]` and
   `SatisfiedBy = All | Any` — so location's fine-or-coarse pair becomes data on the kind instead of
   a second code path. `ActivityPromptHost.Show` then has one switch over the kind and no
   per-kind branches.
2. Delete `RequestPermissionsAndWaitAsync`, the static `OnPermissionResult` event, and the legacy
   request-code branches in `OnRequestPermissionsResult`. Location and background location join the
   queue like everything else.
3. Point the Bluetooth connector's `ensurePermissionAsync` delegate at
   `IPermissionService.RequestAsync(PermissionKind.Bluetooth)`. The preamble already takes
   `Func<CancellationToken, Task>` (`BluetoothKissPreamble.cs:68-77`), so this is a wiring change.
   Translate the `PermissionRequestResult` into the connector's failure at that one boundary.
4. Delete `BluetoothPermissionHelper` and `BluetoothPermissionDecision`. They exist only to serve
   step 3; after it they have no caller.
5. `MainActivity.Instance` becomes one accessor used by the gateway and `LocationService`, replacing
   the seven ad-hoc reads.

Blast radius: **M** — one subsystem (platform adapters), no persisted change, but it changes
user-visible prompt behaviour and must be covered by characterization tests for "denied",
"permanently denied", "abandoned" and "granted while the dialog was open" before the deletion.

An ADR is required: replacing one prompt mechanism with another is expensive to reverse.

---

## 7. Seam 3 — persisted closed sets: three encodings of one field

The pattern here fails silently and permanently, which makes it the most expensive seam to leave
alone.

### 7.1 Port type lives in five places

```mermaid
graph LR
    H["IPortTypeSettings<br/>(the real model)"]
    H --- J["JsonDerivedType<br/>aprs-is / kiss / afsk"]
    H --- E["KissTransportKind enum<br/>no explicit values, _ =&gt; Unknown"]
    H --- R["PortRecord.Type string<br/>+ KissSettingsRecord.Transport"]
    H --- D["PortTypeDisplayName<br/>typeof switch, catch-all"]
    H --- U["EnumDisplayConverter<br/>reverse map, _ =&gt; null"]
    H --- VM["AddEditPortViewModel<br/>24 typeof sites"]
```

Three properties make this dangerous:

- **A fourth type compiles cleanly and persists `null`.** `PortRecordMapper`'s `default` arm sets
  `record.Type = null` (`PortRecordMapper.cs:134-139`). Nothing fails; the row is written and the
  port is unusable on the next read.
- **A fourth type is named "KISS Port n".** `PortTypeDisplayName.DefaultNameTemplate` returns
  `"DefaultKissPortName"` for anything that is not `AprsIsSettings` or `AfskSettings`
  (`PortTypeDisplayName.cs:86-99`) — after a comment at `:79-84` that claims this exact bug was
  fixed. It was fixed for the *third* type and the catch-all was left in place.
- **The reverse map can return null.** `EnumDisplayConverter` maps localized *and* hardcoded English
  display strings back to a type, with `_ => null` (`Converters/UI/EnumDisplayConverter.cs:63-69`).
  A translation change breaks editing.

`KissTransportKind` (`Transports/Kiss/KissConnectionProgress.cs:17-30`) additionally has no explicit
numeric values and a `_ => Unknown` fallback, so reordering members changes nothing today and a new
transport is absorbed silently.

### 7.2 Packet kind lives in three places

`AprsPacket` sealed hierarchy (13 types), `PacketTypes` string constants
(`Data/Mappers/PacketRecordMapper.cs:20-34`), and the persisted `PacketRecord.PacketType` column
(`Data/Entities/PacketRecord.cs:61`, indexed, max length 16). Every string arm is guarded by
`when record.X is not null`, so a stored `Status` row whose owned record is missing becomes
`UnknownPacket` rather than an error (`PacketRecordMapper.cs:56,372-380`), and `MapToPacket` wraps
everything in `catch (Exception) { LogWarning; return null; }` (`:394-403`) — a nullable return that
turns a parse bug into a missing packet.

### 7.3 Settings are two hand-maintained graphs

`AppSettingsDocument` mirrors `AppSettings` 1:1, `AprsSettingsDocument` mirrors `AprsSettings` 26
properties to 26, `MapSettingsDocument` 2 to 2, and `SettingsViewModel`'s constructor is a third
27-line copy (`SettingsViewModel.cs:212-243`). No compiler link exists between them.

Drift has already happened: `[JsonPropertyName("SymbolTableCharacter")]` exists on both graphs
(`AprsSettings.cs:61,71,82`, `AprsSettingsDocument.cs:37,44,51`) but cannot take effect, because
binding goes through `IConfiguration.Bind`, which matches CLR names
(`ConfigurationService.cs:231-234`). The save path writes `Aprs:SymbolTableCharacter`; the load path
binds `Aprs:SymbolTable`; and `LegacySymbolKeyNormalizer` repairs the mismatch **on every load**
(`:32-46,96,124`). A permanent workaround for a schema bug nobody owns.

### 7.4 What the target looks like

For each persisted closed set: **one enum with explicit values, one mapper that owns the strings, one
exhaustive switch with no fallback.**

```mermaid
graph LR
    ENUM["PortType<br/>AprsIs = 1, Kiss = 2, Afsk = 3"] --> MAPPER["PortRecordMapper<br/>the only file with 'aprs-is'"]
    MAPPER --> ROW[("PortRecord.Type")]
    ENUM --> DISPLAY["PortTypeDisplayName<br/>switch over the enum, no catch-all"]
    ENUM --> EDITOR["AddEditPortViewModel<br/>switch over the enum"]
    MAPPER --> MODEL["IPortTypeSettings"]
```

The exhaustive switch is the enforcement: adding `IcomNetwork` to `PortType` fails to compile until
all three consumers handle it. That is the property that is missing today, and it is worth more than
any amount of tidying around the existing code.

Blast radius: **L** per closed set — several subsystems, and `PortType` needs a `T2` mapping test.
The decision to make the enum the canonical representation is expensive to reverse: **ADR required**.

---

## 8. Secondary semantic defects

Each is the same failure at smaller scale. Full evidence in `docs/audits/deslop-ledger.md`.

| # | One fact | Two homes | Consequence |
|---|---|---|---|
| 1 | "is this callsign me?" | six comparison mechanisms (`MessageService:563,567,683,649`, `MessageTemplateService:152`, `HashSet<string>` in the map layer) | inbound dedup keys on the full address while the "for me" test ignores SSID: two copies of one message from `N0CALL-1`/`N0CALL-2` are **not** deduplicated, and an ACK from `N0CALL-2` for a message to `N0CALL-1` is **rejected** (`MessageService:567,683,1167`) |
| 2 | "may this message still change?" | `MessageDelivery.IsOpen` + four hand-written SQL copies (`OutboxMessageStore:227,281,351,388`) + `StoredMessage.IsCancelable`, which is a different set | the UI offers a cancel the store refuses, or refuses one it would allow |
| 3 | "how many times has this failed?" | `AttemptCount`, `RetryCount = AttemptCount - 1` (twice), live `RetryCount++`, display `RetryCount + 1` | four encodings of one integer; off-by-one drift is invisible |
| 4 | "how long do we wait before retrying?" | `SessionCoordinator` jittered exponential, `MessageService` un-jittered exponential, `BeaconService` flat 30 s | three answers to one policy question; two can't be tuned together |
| 5 | "is this fix usable for a position packet?" | `BeaconTransmissionService:137-165` and `LocationCoordinator.IsFreshAt:42,144-149` | a beacon can transmit a fix the map would reject, or vice versa |
| 6 | "what does this template expand to?" | `MessageTemplateService.Apply` (dead in production) and `MessageTemplateDialogViewModel.ApplyTemplate` (live) | the tested implementation is not the shipped one; the two use different dictionary comparison |
| 7 | "what is a valid port configuration?" | throwing property setters on `PortConfig` and `AddEditPortViewModel.TryValidate*` | nine rules duplicated, eight exist **only** in the ViewModel, so any second writer bypasses them; one duplicated rule has a dead branch (`:812` rejects blank host, `:918` substitutes a default) |
| 8 | "how is the database written?" | `SqliteRuntimeWriter` channel + `lock (_gate)`; `SessionStateWriter` separate bounded channel; `AppSavedDataInitializer` writes outside both | three serialization stories for one file; `SingleWriter` is left false |
| 9 | "what is the app data directory?" | `AppDataDirProviderService` exists twice with the same name and interface (core and Android) | two answers for one path |
| 10 | "what is `AlreadyRunning`?" | a start *outcome* treated as a *state* (`IPSessionManager:65`) | how §5.2 becomes silent |

---

## 9. Fact ownership map — the target in one picture

```mermaid
graph TD
    subgraph One owner per fact
        F1["port liveness"] --> O1["PortSessionManager"]
        F2["port desired state"] --> O2["SessionCoordinator"]
        F3["permission grant + outcome"] --> O3["IPermissionService"]
        F4["keep-alive state"] --> O4["KeepAliveService"]
        F5["port type / transport kind"] --> O5["PortType / KissTransportKind enums"]
        F6["packet kind"] --> O6["AprsPacket hierarchy"]
        F7["message delivery state"] --> O7["MessageDelivery"]
        F8["callsign identity"] --> O8["Callsign / AprsAddress"]
        F9["settings shape"] --> O9["AppSettings (one graph)"]
    end

    O1 --> PR1["projection: IsLive → DigipeatRouter"]
    O1 --> PR2["fact: SessionLost → SessionCoordinator"]
    O2 --> PR3["projection: SessionStatus → PortsViewModel"]
    O3 --> PR4["projection: PermissionRequestResult → attention report"]
    O5 --> PR5["projection: display name + name template"]
```

The test for whether the architecture is clean: **every arrow into a consumer is either a command
going down to its owner, or a projection/fact coming up from its owner. There is no arrow that lets
two components compute the same value independently.**

---

## 10. Slice plan

Ordered by dependency, not by size. The ordering *is* the plan.

| # | Slice | Closes | Size | Why here |
|---|---|---|---|---|
| 1 | Session liveness: detach on fault, facts drive the state machine, split outcome from liveness | C2-001, C2-016 | L | the only finding corrupting user-visible state today; everything in `Ports/` depends on it |
| 2 | One permission path: queue owns prompting, one gateway, delete the static event and the Bluetooth decision | C2-002 | M | the seam the operator already paid for; independent of 1 |
| 3 | `PortType` / `KissTransportKind` enums + one mapper + exhaustive switches | C2-003, T2-001 | L | must precede 9 (god-file splits move this code) |
| 4 | Packet kind: mapper owns the strings; unknown is a value, not a null | C2-004 | M | depends on 3 for the mapper shape |
| 5 | Callsign identity: one comparer, SSID-blindness becomes explicit policy | C2-006 | M | independent; needed by 6 |
| 6 | Delivery state: one predicate, generated SQL translation, one `IsOpen` | C2-007, C2-012 | M | depends on 5 for peer equality |
| 7 | Settings: one graph, delete the unreachable `JsonPropertyName`s, keep the normalizer only for real legacy files | C2-009, C2-010 | L | independent; needs a migration story first |
| 8 | Keep-alive: one state owner, one telemetry event per transition | C2-005 | M | independent |
| 9 | God-file splits — `SessionCoordinator`, `MessageService`, `AddEditPortViewModel`, `ReceivedBeaconsMapLayerService`, `AprsInfoFieldParser`, `ConfigurationService` | S2-* | L each | **last**: a 1333-line file with two contradictory state machines does not become correct when cut in half |
| 10 | Enforcement rules A020–A026 + the synthetic-source tests that prove they bite | — | S | last, because each rule needs a codebase that already passes it |

Two ordering notes that matter:

- **Do not split the god files first.** It is the most satisfying work and the least urgent. Splitting
  is a *move*; the semantic fixes are a *reshape*. Doing the move before the reshape gives you two
  files that still disagree, and a diff nobody can review.
- **Slice 2 does not depend on slice 1**, so they can run in either order. If the goal is to stop
  losing Bluetooth connections, do 2 first.

---

## 11. Enforcement — make the slop unable to return

The architecture scanner (`AetherAprs.Tests/Architecture/ArchitectureRule.cs` +
`ArchitectureBoundaryScanner.cs`) already supports exactly the rules this review needs: a rule is a
list of forbidden symbols plus the files allowed to contain them, scanned over production source
text with comments and string literals stripped.

| Rule | Forbids | Allowed in | Prevents |
|---|---|---|---|
| **A020** | `"aprs-is"`, `"kiss"`, `"afsk"`, `"tcp"`, `"bt-spp"`, `"ble"` | `Data/Mappers/PortRecordMapper.cs` | §7.1 returning |
| **A021** | `Dictionary<string,` / `IReadOnlyDictionary<string,` as a return or parameter type | serialization edges, named per file | §B dictionaries |
| **A022** | `object`, `dynamic`, `Activator.CreateInstance`, `Type.GetType`, and `typeof(x) ==` dispatch | composition root, JSON contexts, mappers, `PortTypeDisplayName` | §7.1, `AddEditPortViewModel` |
| **A023** | `catch (Exception` without a rethrow or a domain-result conversion | named resilience owners | §B swallowed exceptions |
| **A024** | production files above a stated line budget | files recorded as legitimately large, with a reason | §S2 |
| **A025** | `MainActivity.Instance` | one activity accessor | §6 |
| **A026** | `RequestPermissions(` | `ActivityPromptHost.Show` only | **the two-path permission bug, mechanically** |

`A026` is the single highest-value rule in this document. It is one symbol, one allowed file, and it
makes the Bluetooth class of defect impossible to reintroduce — the exact thing that a code review
failed to catch.

`A025` is its companion: the static `MainActivity.Instance` and the static `OnPermissionResult` event
are what let the `Activity` become an ambient service locator that any adapter can reach into.

Both are cheap to write and both are provable with the synthetic-source pattern the existing rule
tests use. Each rule must be written *before* the code that satisfies it, so the test fails first.

---

## 12. What I am deliberately not recommending

- **Not a rewrite.** The layers are right; three seams are wrong. That is a reshape, not a rebuild.
- **Not more unit tests at the seams.** A test that both owners agree would pass today, because
  today's tests set up one owner in isolation. The rules in §11 are the durable fix; characterization
  tests are needed only where behaviour is currently unasserted (slices 1, 2, 7).
- **Not renaming.** No `Helper`/`Util`/`Manager` rename appears anywhere in this review as a fix. Each
  deletion above removes a concept, not a word.
- **Not a new abstraction per seam.** Slice 1 removes an interface, slice 2 deletes two types. The net
  direction is fewer types, not more.
- **Not a baseline entry.** `ArchitectureBaseline.Entries` stays empty.

---

## 13. Summary

Three sentences:

1. The application is well layered and badly synchronised: five stateful facts have more than one
   owner, so the build can be green while the app holds two contradictory beliefs.
2. The three seams are process state (session liveness), platform state (permissions and the
   foreground service), and persisted closed sets (port type, packet kind, settings).
3. Fix the facts first, then the shape, then the files — and gate each seam with an architecture rule
   so the second owner cannot come back.
