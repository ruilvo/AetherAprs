<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Phase 0 — Foundation

[Back to the roadmap](../ROADMAP.md)


The prerequisites for doing M1–M7 once. Nine of the fourteen tasks repair a seam; five install the
types and rules the milestones will consume.

---

#### T-001 — Detach the session when the transport faults

| | |
|---|---|
| Size | S |
| Depends on | — |
| Closes | C2-001 |
| ADR | none |

**Files.** `AetherAprs/Services/Ports/PortSessionManager.cs`

**Why.** After a transport fault the coordinator reports **Connected** although no transport was
re-opened, because `RaiseTransportFault` (`PortSessionManager.cs:643-655`) raises the event without
detaching `slot.Session`. `StartAsync` then short-circuits on `slot.Session is not null`
(`:141-147`), `IsRunning` folds `AlreadyRunning` into "running", and `SessionCoordinator` fires
`Connected` (`SessionCoordinator.cs:944-952`). The UI shows a live port that is dead and
`DigipeatRouter` forwards into it.

**Do exactly this.**

1. In `RaiseTransportFault`, before invoking `TransportFaulted`, clear the session for that port under
   the port's own lock: set `slot.Session = null` and increment `slot.Generation`.
2. Leave the logging and the subscriber `try/catch` exactly as they are. The only change is that the
   session is gone before anyone is told about the fault.
3. Replace the `LogWarning` message so it states the consequence: `"Transport fault on port {PortId}; the session was released."`

**Write these tests first.** `AetherAprs.Tests/Seams/PortSessionSeamTests.cs`

- `TransportFault_ReleasesTheSessionBeforeRaisingTheEvent` — start a KISS port through
  `TestPortService.CreateRuntime` with a `ScriptedPortModem`; subscribe to
  `IRuntimePortTelemetry.TransportFaulted`; inside the handler assert `manager.IsRunning(portId)` is
  **false**. This is the assertion that fails today: the handler runs before the session is released.
- `TransportFault_CoordinatorAndManagerAgreeThePortIsDown` — after the fault and after
  `SessionCoordinator` settles to `Degraded`, assert
  `coordinator.FindStatus(portId).State == Connected` equals `manager.IsRunning(portId)`.

Use `TestTimeouts.TestTimeout` with a `TaskCompletionSource(PortTransportFaultEventArgs)`
(`RunContinuationsAsynchronously`) — never `Task.Delay`.

**Do not.**

- Do not set a `PortSessionState` from the manager. `T-003` moves the coordinator onto facts; this task
  only makes the fact true.
- Do not call `StopAsync` from `RaiseTransportFault`; it runs on the modem read loop and would
  re-enter the gate.
- Do not dispose the modem here. Teardown stays in `StartCoreAsync`'s failure path and `StopAsync`.

**Done when.**

- [ ] Both seam tests pass, and the first one fails on `HEAD` before the change.
- [ ] `PortSessionManagerTests` (12) and `PortServiceTransportFaultTests` (2) still pass unchanged.
- [ ] Build clean; architecture suite green; ledger row `C2-001` marked closed with the hash.

---

#### T-002 — Split a start *outcome* from a liveness *fact*

| | |
|---|---|
| Size | S |
| Depends on | T-001 |
| Closes | C2-004 |
| ADR | none |

**Files.** `AetherAprs/Services/Ports/IPortSessionManager.cs`,
`AetherAprs/Services/Ports/PortSessionManager.cs`,
`AetherAprs/Services/Ports/PortSessionController.cs`,
`AetherAprs/Services/Ports/PortSessionStartResult.cs` (if the type is not already in its own file)

**Why.** `PortSessionStartResult.IsRunning` folds `AlreadyRunning` into "running". A refusal to do
work is therefore indistinguishable from success at every call site, which is how T-001's bug stayed
silent.

**Do exactly this.**

1. Rename the type to `PortSessionStartOutcome` and reduce it to one closed set plus an optional error:
   `Started`, `AlreadyRunning`, `Cancelled`, `Failed`, each with an explicit numeric value.
2. Delete the `IsRunning` property. Callers that need liveness ask `IPortSessionManager` (T-004 adds
   the projection).
3. In `PortSessionController.ConnectAsync`, treat `AlreadyRunning` as a **failure to bring the port
   up on this attempt**: throw `InvalidOperationException` carrying the outcome, exactly the way an
   unsupported outcome is handled today. The coordinator will then observe a fault and retry against a
   session that no longer exists (because T-001 released it).
4. Update every caller. There are three: `PortSessionController`, `PortService`, and the tests.

**Write these tests first.** `AetherAprs.Tests/Services/Ports/PortSessionStartOutcomeTests.cs`

- `EveryOutcome_HasAnExplicitNumericValue` — `Assert.Equal(1, (int)PortSessionStartOutcome.Started)`
  and so on for all four. This is the `T2` guard: reordering members must fail the build.
- `AlreadyRunning_IsNotSuccess` — start the same port twice through a real `PortSessionManager`;
  assert the second call returns `AlreadyRunning` **and** that
  `PortSessionController.ConnectAsync` throws rather than returning.

**Do not.**

- Do not keep `IsRunning` as an extension method or a computed property "for compatibility".
- Do not add a fifth member for a case you meet in passing. Stop and report.

**Done when.**

- [ ] No production file references `PortSessionStartResult` or `.IsRunning`.
- [ ] The mapping test exists and passes.
- [ ] Build clean; full suite green; `C2-004` closed.

---

#### T-003 — The coordinator moves its state machine only on a fact it was given

| | |
|---|---|
| Size | M |
| Depends on | T-001, T-002 |
| Closes | C2-003, C2-005 |
| ADR | none |

**Files.** `AetherAprs/Services/Ports/SessionCoordinator.cs`

**Why.** `ReconnectLoopAsync` fires `PortSessionTrigger.Connected`
(`SessionCoordinator.cs:944-952`) whenever `ConnectAsync` returns without throwing. It infers
liveness from a return value instead of being told. `ConnectOnceAsync` goes further and synthesises
`new PortSessionStatus(portId, PortSessionState.Connected)` (`:445-470`) without writing `_ports` at
all, so a one-shot connect reports Connected to its caller while `FindStatus` still says Stopped.

**Do exactly this.**

1. Add to `ISessionPortController` a way to read the fact after a connect attempt:
   `bool IsLive(Guid portId)`. Implement it in `PortSessionController` by asking
   `IPortSessionManager.IsRunning(portId)` — one call, no logic.
2. In `ReconnectLoopAsync`, fire `PortSessionTrigger.Connected` only when `_portController.IsLive(portId)`
   is true. When it is false, fall through to the fault path with a message naming the port.
3. In `ConnectOnceAsync`, replace the synthesised status: after a successful `ConnectAsync`, read
   `FindStatus` and return **that**, or fail if `IsLive` is false. A one-shot connect that did not
   produce a live session must return `Degraded`, not `Connected`.
4. Do not add a second retry counter. `retryCount` stays the only one that reaches the database and the
   UI; T-004 reconciles the manager's counter.

**Write these tests first.** Append to `AetherAprs.Tests/Seams/PortSessionSeamTests.cs`

- `ConnectOnce_ReportsTheObservedStateNotAnAssumption` — one-shot connect on a modem whose `Start`
   does nothing; assert `FindStatus(portId).State == Degraded` and that the returned status equals
  `FindStatus`.
- `Reconnect_ReportsConnectedOnlyWhenTheManagerIsLive` — fault the port, let the reconnect run
  against a factory that returns an already-running session; assert the coordinator never reaches
  `Connected`.

**Do not.**

- Do not change `PortSession`'s transition table (`PortSession.cs:120-147`) in this task. It is
  correct; the caller was lying to it.
- Do not delete `ApplyObservation`'s state preservation (`:1052`) — `T-004` decides its fate.

**Done when.**

- [ ] `SessionCoordinatorTests` (14) pass, with the two tests above added.
- [ ] `ConnectOnceAsync` contains no constructed `PortSessionStatus`.
- [ ] Build clean; `C2-003`, `C2-005` closed.

---

#### T-004 — One registry, one gate, one retry count, one state vocabulary

| | |
|---|---|
| Size | M |
| Depends on | T-001, T-002, T-003 |
| Closes | C2-002, C2-006, C2-007, C2-008, C2-009, S7-004, T2-002, T2-003 |
| ADR | required: "Session liveness has one owner" |

**Files.** `AetherAprs/Services/Ports/SessionCoordinator.cs`,
`AetherAprs/Services/Ports/PortSessionManager.cs`,
`AetherAprs/Services/Ports/IPortSessionManager.cs`,
`AetherAprs/Services/Ports/PortService.cs`

**Why.** Two registries (`SC._ports` and `PSM._slots`), two per-port gates, two retry counters in
different units, two token trees, two restart sweeps with the same result type, and two dead
projections (`RunningPortIds`, `TrackedPortCount`) keep the illusion of two owners alive.

**Do exactly this.**

1. **Delete the dead projections.** `PortSessionManager.RunningPortIds` and `TrackedPortCount` have no
   reader. Delete them from the interface and the implementation.
2. **Give the manager the only liveness projection.** `IPortSessionManager` keeps `IsRunning(Guid)` and
   gains the one thing the coordinator needs in addition: `PortSessionLiveness GetLiveness(Guid)`
   returning `Live | Stopping | NotRunning`. Implement it from `slot.Session is not null` and
   `slot.Closing` so the three fields become one vocabulary.
3. **Delete the coordinator's second gate.** `SessionCoordinator._gate` and `_supervisions` exist to
   stop two reconnects for one port. The manager's per-slot `SemaphoreSlim Gate` already does that;
   delete `_supervisions` and take the manager's gate for the whole reconnect attempt.
4. **One retry count.** Delete `SessionSlot.FailedAttempts`. The transport's attempt number comes from
   the coordinator: extend `ISessionPortController.ConnectAsync` to accept `int attempt`, and pass it
   through to `KissConnectionContext`. The coordinator's `retryCount` becomes the only counter.
5. **One sweep.** Delete `PortSessionManager.StopAllAsync` and keep `SessionCoordinator.StopCoreAsync`,
   calling `ISessionPortManager.StopAsync` per port. The result type `PortSessionStopResult` stays and
   is produced in one place.
6. **Explicit numeric values** on `PortSessionState` (`SessionCoordinator.cs:28-34`) and
   `SessionLifecycleState` (`:19-26`), because both are persisted (`SessionStateStore`).
7. **One teardown constant.** `SessionCoordinator`'s 10 s and `PortService`'s literal 10 s become one
   `internal static readonly TimeSpan TeardownTimeout` declared once and referenced.

**Write these tests first.**

- `AetherAprs.Tests/Models/Ports/PersistedPortStateMappingTests.cs` —
  `Assert.Equal(1, (int)PortSessionState.Stopped)` … for every member of both enums.
- `AetherAprs.Tests/Seams/PortSessionSeamTests.cs` —
  `EveryTransition_LeavesBothOwnersConsistent` — a `[Theory]` over
  (start, stop, fault, reconnect, cancel, dispose): drive each, then assert the
  `AssertAgreement` helper from T-001 holds.
- `AetherAprs.Tests/Services/Ports/PortSessionManagerTests.cs` — a case per `PortSessionLiveness`
  member, proving `GetLiveness` reports it.

**Do not.**

- Do not leave `_supervisions` "just for telemetry". If telemetry needs it, telemetry reads the
  manager.
- Do not add a `Manager`/`Helper`/`Coordinator2` type. The new vocabulary goes on the existing
  interface.

**Done when.**

- [ ] One liveness registry, one gate, one retry count, one stop sweep. `grep -c "FailedAttempts"`
      is zero.
- [ ] The ADR is written, its roadmap index row added, and `Decisions` bumped to 31.
- [ ] Build clean; architecture green; all `C2-00x` seam IDs closed.

---

#### T-005 — `PermissionKind` carries the request shape

| | |
|---|---|
| Size | S |
| Depends on | — |
| Closes | C2-013, T6-002 |
| ADR | none |

**Files.** `AetherAprs/Services/Platform/PermissionKind.cs`,
`AetherAprs.Android/MainActivity.cs`, `AetherAprs.Android/Services/Platform/AndroidPermissionService.cs`

**Why.** Location needs two permissions with an "either is enough" rule; everything else needs one
with "all are required". That difference is currently a **separate code path**
(`RequestPermissionsAndWaitAsync`), because the queue's `Show(PermissionKind, int)` cannot express it.

**Do exactly this.**

1. Add to `PermissionKind` a static mapping table — one entry per member — of
   `(string[] Permissions, PermissionSatisfaction Satisfaction)` where `PermissionSatisfaction` is a
   two-member enum `All | Any` with explicit numeric values.
   - `Notifications` → `[POST_NOTIFICATIONS]`, `All`
   - `Bluetooth` → `[BLUETOOTH_SCAN, BLUETOOTH_CONNECT]`, `All`
   - `Audio` → `[RECORD_AUDIO]`, `All`
   - `Location` → `[ACCESS_FINE_LOCATION, ACCESS_COARSE_LOCATION]`, `Any`
   - `BackgroundLocation` → `[ACCESS_BACKGROUND_LOCATION]`, `All`
   - `BatteryOptimization` → no runtime permission; the table returns an empty array and the gateway
     routes it to the settings intent as today.
2. The table lives in the **core** `PermissionKind` file as an `internal static` method that returns
   the Android permission *names* as strings — core may not reference `Android.Manifest`, so the names
   are literals here and `A020`-style literals are acceptable in this one file because they are the
   platform contract, not a domain closed set. Add the file to `A020`'s allowed list when T-014 lands.
3. Make `PermissionSatisfaction`'s switch exhaustive with a throwing `default`.
4. Delete every per-kind branch in `MainActivity` that re-derives the mask:
   `RequestNotificationPermissionAsync` (`:97-121`), `RequestBluetoothPermissionAsync`
   (`:127-156`), `RequestAudioPermissionAsync` (`:162-179`) become thin calls through the gateway, or
   are deleted if the gateway covers them (T-007 does the deletion).

**Write these tests first.** `AetherAprs.Tests/Services/Platform/PermissionKindTests.cs`

- `EveryKind_HasARequestShape` — loop `Enum.GetValues<PermissionKind>()`, call the resolver, assert no
  throw and a non-null array for every member except `BatteryOptimization`.
- `Location_IsSatisfiedByAny_EverythingElseByAll` — the two assertions that name the platform rule.
- `EverySatisfaction_HasAnExplicitNumericValue`.

**Do not.**

- Do not put the Android permission strings anywhere else. One table.
- Do not model `BatteryOptimization` as a runtime permission; it is a settings intent and stays one.

**Done when.**

- [ ] `MainActivity` has no per-kind permission array literal left except inside `ActivityPromptHost`.
- [ ] The three tests pass; build clean; `C2-013`, `T6-002` closed.

---

#### T-006 — One prompt mechanism: delete the second one

| | |
|---|---|
| Size | M |
| Depends on | T-005 |
| Closes | C2-010, C2-011 |
| ADR | required: "One permission prompt path" |

**Files.** `AetherAprs.Android/MainActivity.cs`

**Why.** `PermissionRequestQueue` documents its own invariant
(`Services/Platform/PermissionRequestQueue.cs:18-28`): the platform shows one dialog at a time and
answers on a global callback, so overlapping prompts let one answer settle the wrong waiter. But
`RequestPermissionsAndWaitAsync` (`MainActivity.cs:500-535`) calls `RequestPermissions` directly,
outside that gate, completed through a **static** multicast event on the `Activity` class
(`MainActivity.cs:90`), with its own 30-second timeout beside the queue caller's own
(`MainActivity.cs:192`).

**Do exactly this.**

1. Delete `RequestPermissionsAndWaitAsync` (`:500-535`).
2. Delete the static event `public static event Action<int, string[], Permission[]>? OnPermissionResult`
   (`:90`) and its invocation (`:718`).
3. Delete the legacy request-code branches `LocationPermissionRequestCode` / `BackgroundLocationPermissionRequestCode`
   (`:68-69`), the fields, and the `:720-731` branches in `OnRequestPermissionsResult`.
4. `ActivityPromptHost.Show` becomes the only caller of `RequestPermissions`. It already has the kind;
   it now reads the array and the satisfaction rule from T-005's table and records the satisfaction
   mode for the answer.
5. `OnRequestPermissionsResult` keeps only: the queue's `TryTakeKind` path, the satisfaction rule for
   that kind, and the telemetry line.

**Write these tests first.** `AetherAprs.Tests/Seams/PermissionSeamTests.cs`

- `SingleFlightPromptHost` — the fake from `docs/audits/seam-test-strategy.md` §3 P3: `Show` throws if
  a second prompt is shown while the first is outstanding.
- `EveryPromptPath_GoesThroughTheQueue` — a `[Theory]` over every `PermissionKind`; request each
  through `IPermissionService`, assert `SingleFlightPromptHost.ShowCount == 1` per request and that no
  exception was thrown from the fake.
- `ConcurrentRequests_NeverOverlapInTheHost` — start every kind concurrently; the fake must never
  observe two outstanding prompts.

**Do not.**

- Do not keep the static event "for the location path". Location joins the queue.
- Do not add a `bool` parameter to `Show`. The satisfaction mode comes from the kind.

**Done when.**

- [ ] `grep -n "RequestPermissions(" AetherAprs.Android` matches exactly one call site.
- [ ] `grep -n "OnPermissionResult" AetherAprs.Android` returns nothing.
- [ ] The three seam tests pass; the ADR is written with the index row and `Decisions` bumped.
- [ ] Build clean; `C2-010`, `C2-011` closed.

---

#### T-007 — The Bluetooth connector asks the same question as everything else

| | |
|---|---|
| Size | M |
| Depends on | T-005, T-006 |
| Closes | C2-012 |
| ADR | none |

**Files.** `AetherAprs.Android/Services/Transports/BluetoothKissStreamConnector.cs`,
`AetherAprs.Android/Services/Transports/BluetoothLeKissStreamConnector.cs`,
`AetherAprs.Android/Services/Transports/BluetoothKissPreamble.cs`

**Why.** The connector reaches the prompt through
`BluetoothKissPreamble → BluetoothPermissionHelper.EnsurePermissionAsync`, which asks "granted?" with
its own check, asks "should we prompt?" with its own rationale test, classifies with
`BluetoothPermissionDecision.Classify` instead of `PermissionRequestPolicy.Evaluate`, and returns a
**thrown exception** instead of a `PermissionRequestResult`. It therefore never records
`_promptedKinds` and never reports to `IPermissionAttentionReporter`, so a permanent Bluetooth denial
found here is not remembered as permanent.

**Do exactly this.**

1. `BluetoothKissPreamble.PrepareAsync` already takes `Func<CancellationToken, Task> ensurePermissionAsync`
   (`:71`). Both connectors pass `BluetoothPermissionHelper.EnsurePermissionAsync`; change them to pass
   a delegate that calls `IPermissionService.RequestAsync(PermissionKind.Bluetooth, ct)` and then
   translates the result at that one boundary:
   - `Granted` → return
   - `Denied` / `PermanentlyDenied` → throw `UnauthorizedAccessException` with the localized message
   - `Unavailable` → throw `TimeoutException`
2. Inject `IPermissionService` into both connectors through the constructor. They are created by
   `ModemFactory`; thread it through there.
3. Leave every other line of `BluetoothKissPreamble` unchanged. Its stage reporting is correct.

**Write these tests first.** Append to `AetherAprs.Tests/Seams/PermissionSeamTests.cs`

- `BluetoothConnector_Denied_ReportsOnceAndThrows` — a substitute `IPermissionService` returning
  `Denied`; assert one `Report` on the attention reporter, zero `_promptedKinds` writes from the
  connector, and an `UnauthorizedAccessException`.
- `BluetoothConnector_Granted_DoesNotPrompt` — `Granted`; assert zero prompt-host calls.

**Do not.**

- Do not keep `BluetoothPermissionHelper` for the `GetAdapterOrThrow` method. Move that call into the
  connectors' `getAdapter` delegate and delete the type (T-008).

**Done when.**

- [ ] Both connectors resolve `IPermissionService` and call it.
- [ ] The two tests pass; build clean; `C2-012` closed.

---

#### T-008 — Delete the second permission classifier

| | |
|---|---|
| Size | S |
| Depends on | T-007 |
| Closes | C2-013, S8-002, S8-003 |
| ADR | none |

**Files to delete.** `AetherAprs.Android/Services/Bluetooth/BluetoothPermissionHelper.cs`,
`AetherAprs.Android/Services/Bluetooth/BluetoothPermissionDecision.cs`, and their test files.

**Why.** After T-007 they have no production caller. `PermissionRequestPolicy` is the only
classification, `AndroidPermissionService.Read` is the only grant reader.

**Do exactly this.**

1. Delete both types and both test files. Their behaviour is now asserted through the seam tests in
   `PermissionSeamTests`.
2. In `AndroidPermissionService.Read` (`:144-157`), replace the per-kind `switch` with a read driven by
   T-005's table: read every permission in the entry, fold with the satisfaction rule, `BatteryOptimization`
   keeps its `PowerManager` branch. Delete the `_ => false` arm.
3. In `HasRationale` (`:230-243`), same treatment: suggest a rationale if **any** permission in the
   entry suggests one. Delete the `_ => false` arm.
4. Delete the duplicate location OR-rule at `Services/Platform/LocationService.cs:140-142` and
   `MainActivity.cs:424`; both call `IsGranted(kind)` on the gateway.
5. Delete the second grant-recheck log at `MainActivity.cs:286-295`; `PermissionGrantTracker` owns it.

**Write these tests first.** Append to `PermissionSeamTests`

- `Read_FoldsEveryKindByItsSatisfactionRule` — a `[Theory]` over the kinds, with the platform
  substitute reporting one granted and one denied; `Any` yields Granted, `All` yields Denied.

**Do not.**

- Do not leave a `BluetoothPermissionHelper.GetAdapterOrThrow` behind. If a caller remains, it belongs
  on the connector.

**Done when.**

- [ ] `grep -rn "BluetoothPermission" AetherAprs AetherAprs.Android AetherAprs.Tests` returns nothing.
- [ ] Build clean; `C2-013`, `S8-002`, `S8-003` closed.

---

#### T-009 — `PortType` is an enum with one owner

| | |
|---|---|
| Size | L |
| Depends on | — |
| Closes | C2-018, C2-019, S1-001, S8-005 |
| ADR | required: "Port type is an enum with explicit values" |

**Files.** new `AetherAprs/Configuration/PortType.cs`,
`AetherAprs/Configuration/PortConfig.cs`,
`AetherAprs/Data/Mappers/PortRecordMapper.cs`,
`AetherAprs/Configuration/PortTypeDisplayName.cs`,
`AetherAprs/Data/Entities/PortRecord.cs`

**Why.** One closed set has five encodings: the polymorphic settings hierarchy with
`[JsonDerivedType]` strings, `KissTransportKind`, the persisted `PortRecord.Type` strings, a `typeof`
display map, and a reverse map from localized text. Adding a fourth type compiles cleanly and
`PortRecordMapper`'s `default` arm (`:134-139`) writes `record.Type = null`, which is unreadable on the
next load. `PortTypeDisplayName.DefaultNameTemplate` (`:86-99`) returns `"DefaultKissPortName"` for
anything unknown — after a comment at `:79-84` claiming that exact bug was fixed.

**Do exactly this.**

1. Create `PortType` with explicit values and document that the numbers are stored:
   ```csharp
   public enum PortType
   {
       AprsIs = 1,
       Kiss = 2,
       Afsk = 3,
   }
   ```
2. Give `IPortTypeSettings` a `PortType Type { get; }` member; implement it in each of the three
   settings records as a constant.
3. `PortRecordMapper` becomes the **only** file containing the strings. `ToRecord` writes
   `record.Type = ToStorageString(settings.Type)`; `ToTypeSettings` switches on a parsed
   `PortType` and its `default` **throws** `ArgumentOutOfRangeException` naming the value.
4. Add the strict parse next to the mapper: `TryParsePortType(string, out PortType)` and
   `ToStorageString(PortType)`, both exhaustive, both with a throwing `default`.
5. `PortTypeDisplayName.ForType` takes `PortType` (not `Type?`) and switches exhaustively — no
   catch-all. `ForSettingObject` reads `settings.Type`. `DefaultNameTemplate` takes `PortType` and
   switches exhaustively: `AprsIs → DefaultAprsIsPortName`, `Afsk → DefaultAfskPortName`,
   `Kiss → DefaultKissPortName`.
6. Change `PortConfig`'s consumers to read `TypeSettings.Type` where they currently do
   `TypeSettings is KissSettings`. There are nine; the two-parameter switches in
   `AddEditPortViewModel` move in T-011.

**Write these tests first.** `AetherAprs.Tests/Data/Mappers/PortTypeMappingTests.cs`

- `EveryPortType_HasAnExplicitNumericValue` — 1, 2, 3 asserted literally.
- `EveryPortType_RoundTripsThroughItsRecord` — iterate `Enum.GetValues<PortType>()`, build a
  `PortConfig` of that type via a test factory, `ToRecord`, `ToTypeSettings`, assert the type comes
  back and `ToParse(ToStorageString(t)) == t`.
- `EveryPortType_HasADisplayNameAndANameTemplate` — iterate the enum, assert neither call throws and
  neither returns a fallback (`PortTypeUnknown`, `DefaultKissPortName` for a non-KISS type).
- `AnUnknownStoredType_IsReportedNotIgnored` — a record with `Type = "icom"` produces
  `ReportUnusable`, not a `null` type.

**Do not.**

- Do not add `Icom` to the enum now. M6 (T-062) adds it, and the exhaustive switches are what make
  that a compile error rather than a silent `null`.
- Do not delete `IPortTypeSettings`. It stays; it now carries its own `PortType`.

**Done when.**

- [ ] The three `A020` literals exist only in `PortRecordMapper.cs`.
- [ ] The four tests pass; the ADR is written with the index row and `Decisions` bumped.
- [ ] Build clean; `C2-018`, `C2-019`, `S1-001` closed. (S8-005 deferred to separate validation task.)

---

#### T-010 — `KissTransportKind` gets explicit values and no silent fallback

| | |
|---|---|
| Size | S |
| Depends on | — |
| Closes | T2-001, T6-001 |
| ADR | none |

**Files.** `AetherAprs/Transports/Kiss/KissConnectionProgress.cs`

**Do exactly this.**

1. Give `KissTransportKind` explicit values: `Unknown = 0`, `Tcp = 1`, `BluetoothClassicSpp = 2`,
   `BluetoothLe = 3`. It is persisted inside the connection-progress entries, so the numbers are part
   of the contract.
2. `KissTransportKindResolver.FromSettings` switches exhaustively over `IKissTransportSettings`'s
   three derivations and throws `ArgumentOutOfRangeException` for anything else. The `_ => Unknown`
   arm is deleted; `Unknown` stays only as the "no session yet" value.
3. `AddEditPortViewModel`'s own `_ => throw new InvalidOperationException($"Unsupported KISS transport type ...")`
   (`:956`) is already exhaustive-by-throw and stays until T-011.

**Write these tests first.** `AetherAprs.Tests/Transports/Kiss/KissTransportKindTests.cs`

- `EveryTransportKind_HasAnExplicitNumericValue`.
- `EveryTransportSettings_ResolvesToItsKind` — a `[Theory]` over the three settings records.
- `AnUnknownSettingsType_Throws` — pass a fake `IKissTransportSettings` derivation and assert
  `ArgumentOutOfRangeException`.

**Done when.** Build clean; three tests pass; `T2-001`, `T6-001` closed.

---

#### T-011 — The port editor dispatches on the enum, not on a type name

| | |
|---|---|
| Size | M |
| Depends on | T-009, T-010 |
| Closes | T5-001, S9-005 |
| ADR | none |

**Files.** `AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs`,
`AetherAprs/Views/Pages/AddEditPortPage.axaml`,
`AetherAprs/Converters/UI/TypeNameToIsVisibleConverter.cs` (delete)

**Why.** The ViewModel compares `typeof(...)` at 24 sites and the view compares `Type.Name` strings at
six, so renaming a settings type keeps the build green and makes a form section vanish.

**Do exactly this.**

1. Replace the 24 `typeof` sites with `SelectedPortSettingsType` / `_settings.Type` comparisons against
   `PortType` members, and `SelectedKissTransportType` against `KissTransportKind`.
2. Expose six view-model projections for the view sections and bind `IsVisible` to them:
   `IsAprsIsSectionVisible`, `IsKissSectionVisible`, `IsAfskSectionVisible`, `IsTcpSectionVisible`,
   `IsBluetoothLeSectionVisible`, `IsBluetoothClassicSectionVisible`. Each is
   `=> SelectedPortSettingsType == PortType.X` or the transport equivalent, and each is raised from the
   existing selection change handler.
3. Convert `AddEditPortPage.axaml:104,136,171,184,231,266` to bind those projections. Delete the
   converter resource at `:26` and the file.
4. The `new AprsIsSettings` / `new KissSettings` / `new AfskSettings` sites (`:866-953`) stay — they
   construct the result of an explicit selection, which is legitimate.

**Write these tests first.** `AetherAprs.Tests/ViewModels/Pages/AddEditPortViewModelSectionTests.cs`

- `EveryPortType_ShowsExactlyOneSection` — a `[Theory]` over `PortType`; set the selection, assert
  exactly one of the three section projections is true.
- `EveryKissTransport_ShowsExactlyOneTransportSection` — the same over `KissTransportKind`'s three
  real members.

**Do not.** Do not leave `TypeNameToIsVisibleConverter` registered anywhere.

**Done when.**

- [ ] `grep -c "typeof(" AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs` is zero.
- [ ] The converter file is deleted; both tests pass; build clean; `T5-001`, `S9-005` closed.

---

#### T-012 — The value objects the modem work will need

| | |
|---|---|
| Size | M |
| Depends on | — |
| Closes | T3-001 (partial), S8-007 |
| ADR | required: "Domain quantities are value objects" |

**Files.** new files under `AetherAprs/Models/Quantities/`; call sites in
`AetherAprs/Configuration/AfskSettings.cs`, `AetherAprs/Modems/Afsk/*`,
`AetherAprs.Android/Services/Platform/AudioStreamService.cs`,
`AetherAprs.Android/Services/Platform/AudioPlaybackService.cs`

**Why.** M1 introduces `ModemProfile` carrying a baud rate and two tone frequencies. Without value
objects it becomes another primitive-obsessed record, and every later milestone inherits it. `44100` is
also hardcoded in four places.

**Do exactly this.**

1. Create three `readonly record struct`s, each with a `TryCreate` that validates and a `Value`
   property, each `sealed` by nature, each with an XML doc stating its unit:
   - `Hertz` — non-negative, finite. `Hertz.Zero`.
   - `BaudRate` — positive integer, finite.
   - `SampleRate` — positive, and `SampleRate.FromDevice(int)` for the one place a platform reports it.
2. `AfskSettings`' TX timing fields stay `int` millisecond values in this task; only frequency and baud
   move. Renaming the rest is M2's job.
3. Replace the four `44100` literals with `SampleRate.CdAudio` and route it through the interfaces'
   `SampleRate` property, so the constant has one home.
4. `AfskModulator`'s `const` frequencies and baud become `Hertz`/`BaudRate` values supplied by the
   caller. This is the *only* DSP change in this task; T-015 gives them a profile to live in.

**Write these tests first.** `AetherAprs.Tests/Models/Quantities/QuantityTests.cs`

- One file, one `[Theory]` per type: valid values construct; zero/negative/NaN/infinite are rejected
  with `TryCreate` returning false; equality and `GetHashCode` agree.
- `EverySampleRateLiteral_HasOneHome` — a source-text test asserting `44100` appears only in
  `SampleRate`.

**Do not.**

- Do not add `Latitude`/`Longitude`/`Speed`/`Course` here. Positions travel as the `Geo.Coordinate`
  package type today and changing that is its own task with its own ADR (it reaches the map layer and
  the persisted packet rows). Record it as `Deferred` in the ledger with this reason.
- Do not give the structs implicit conversions from `double`; that defeats the point.

**Done when.**

- [ ] The three types exist with tests; `44100` has one home.
- [ ] The ADR is written with the index row and `Decisions` bumped.
- [ ] Build clean; `T3-001` marked partial, `S8-007` closed.

---

#### T-013 — The seam test harness and its first three tests

| | |
|---|---|
| Size | M |
| Depends on | T-001 … T-004 (for the first test to pass) |
| Closes | — (enables everything in `docs/audits/seam-test-strategy.md`) |
| ADR | none |

**Files.** new `AetherAprs.Tests/Seams/SeamAssertions.cs`,
`AetherAprs.Tests/Seams/PortSessionSeamTests.cs` (created in T-001),
`AetherAprs.Tests/Seams/SingleFlightPromptHost.cs`

**Do exactly this.**

1. Create `SeamAssertions` with `AssertPortOwnersAgree(PortRuntime, Guid)`: reads
   `SessionCoordinator.FindStatus`, `IPortSessionManager.IsRunning`, and asserts exactly one of them
   says live. One sentence of doc comment: *the two registries may never disagree*.
2. Create `SingleFlightPromptHost` exactly as `docs/audits/seam-test-strategy.md` §3 P3 specifies:
   `Show` throws if a second prompt is shown while one is outstanding; expose `ShowCount`.
3. Keep the three tests already written in T-001 and T-003 in this folder. They are the register
   entries 1 and 2.
4. Add a file-header comment to each `*SeamTests.cs` stating its invariant in one sentence. That is
   what makes the folder readable as a list of defended invariants.

**Write these tests first.** The harness itself is the deliverable; the proof is that
`AssertPortOwnersAgree` **fails** when you deliberately reintroduce T-001's bug (comment out the
`slot.Session = null` line, run, see red, revert). Record that you did this in the commit body.

**Do not.**

- Do not substitute `IPortSessionManager` in a port-session seam test. Substituting an owner under
  test puts the test back at the altitude it was meant to leave.
- Do not use `Task.Delay` in a seam test. Advance `TestClock`; wait on a TCS with
  `TestTimeouts.TestTimeout`.

**Done when.** The harness exists, the mutation check was performed and recorded, and the folder
documents two invariants.

---

#### T-014 — The enforcement rules

| | |
|---|---|
| Size | M |
| Depends on | T-009, T-010, T-011 (so `A020`/`A022` pass), T-006 (so `A026` passes) |
| Closes | — (prevents recurrence of `S1`, `S2`, `S6`, `S9`, `S10`) |
| ADR | none |

**Files.** `AetherAprs.Tests/Architecture/ArchitectureBoundaryScanner.cs`,
new `AetherAprs.Tests/Architecture/ArchitectureBoundaryScannerPhase0Tests.cs`

**Do exactly this.**

1. Add `A020`–`A030` to the scanner, exactly as tabulated in §5.1, with the allowed-file lists.
2. For each rule write one synthetic-source test in the `ArchitectureBoundaryScannerTests` style: feed
   a fabricated `ScannedSource` containing the forbidden symbol, assert the violation id appears. Write
   each test **before** adding the rule, and watch it fail for the missing rule.
3. `A024` needs a budget number. Set it to 600 physical lines and list exactly the files this roadmap
   allows above it: `MessageService.cs`, `SessionCoordinator.cs`, `AprsInfoFieldParser.cs`,
   `MainActivity.cs`, `BluetoothLeGattDuplexStream.cs`, `AddEditPortViewModel.cs`,
   `ReceivedBeaconsMapLayerService.cs`, `AprsIsModem.cs`, `ConfigurationService.cs` — each with a
   one-line reason. Every one of them is scheduled for a split in Phase 8, and its entry is deleted in
   the task that splits it.

**Do not.** Do not add a baseline entry. If a rule cannot pass, the code moves or the rule is wrong.

**Done when.** Eleven rules exist, eleven synthetic-source tests prove they bite, the real tree is
green, and the suite count has risen by eleven.

---

## Phase 1 — M1: Receiver robustness
