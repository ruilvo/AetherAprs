<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Deslop ledger — Phase A

Output of Phase A of `docs/prompts/deslop.md`. Findings only; no production code was changed to
produce this document. The architectural argument behind the ordering is in
`docs/audits/architecture-review.md`.

- Baseline: `HEAD` = `b12d70d`, working tree clean at audit start.
- Build: `dotnet build AetherAprs.slnx` → 0 warnings, 0 errors.
- Tests: `dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --no-build` → **3627 passed**.
- Work in flight: none. Nothing in this ledger is someone's active branch.
- `ArchitectureBaseline.Entries` is empty and must stay empty.

Line numbers are physical file lines. `Path:line` refers to the current `HEAD`.

Rule column: `C2` = the operating contract's "one concept, one home", used for findings where one
fact has two owners that can disagree at runtime. `S1`–`S8` are the smell classes, `T1`–`T10` the
typing law, `A0xx` an existing architecture rule that already applies.

Blast radius per ADR-0030: S = 1–2 files, no persisted change; M = one subsystem;
L = several subsystems and/or persisted change with acceptance criteria that could fail;
XL = cross-cutting: composition root, platform layer, persisted schema, or a new protocol/hardware
path.

---

## 1. Semantic findings — one fact, several owners

Ordered by user-visible risk. These are the findings the application actually suffers from.

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| C2-001 | Ports | `Services/Ports/PortSessionManager.cs:643-655` `RaiseTransportFault` logs and raises the event, never detaches `slot.Session`; `PortSessionManager.cs:141-147` `StartAsync` returns `AlreadyRunning` while `slot.Session` is non-null; `IPortSessionManager` `IsRunning => Started or AlreadyRunning`; `Services/Ports/PortSessionController.cs:49-52` returns normally; `Services/Ports/SessionCoordinator.cs:944-952` fires `PortSessionTrigger.Connected` | After any transport fault the coordinator reports **Connected** although no transport was re-opened. The UI shows a live port that is dead, and `DigipeatRouter` forwards into it because it trusts `PSM.IsRunning` (`DigipeatRouter.cs:226-234`). | C2 | L | — | 1 |
| C2-002 | Ports | `SessionCoordinator.cs:200` `_ports` vs `PortSessionManager.cs:36` `_slots`; `SC:300-309`/`SC:312-318` vs `PSM:66-84`; both doc-comment ownership claims `SC:100-120`, `IPortSessionManager:151-162`; `PortService.cs:41-42` holds both | Two independent registries of "which ports are running", consumed by different features. They can silently disagree; nothing asserts equality. | C2 | L | — | 1 |
| C2-003 | Ports | `SessionCoordinator.cs:445-470` `ConnectOnceAsync` returns a synthesized `PortSessionStatus(Connected)` without writing `_ports`; `SC:1052` `ApplyObservation` preserves the previous `State` | A normal one-shot connect reports Connected to its caller while `FindStatus` still reports Stopped. The two registries drift without any fault. | C2 | M | C2-002 | 1 |
| C2-004 | Ports | `PortSessionStartResult` mixes request outcome with state: `Cancelled`/`Failed`/`AlreadyRunning`/`Started`, plus `IPortSessionManager.IsRunning` folding `AlreadyRunning` into "running" | A refusal to do work is indistinguishable from success at every call site, which is what makes C2-001 silent. | C2 | S | — | 1 |
| C2-005 | Ports | Two state representations: `PortSessionState` machine (`SC:28-34`, driven at `SC:654,898,1080`) vs implicit state across `slot.Session is not null`, `slot.Closing` (`PSM:477,514,620`), `_disposeState` (`PSM:44,244,318`) | No shared vocabulary for port state; "stopping" means three different things. | C2 | M | C2-002 | 1 |
| C2-006 | Ports | Two per-port gates: `SC._gate` + `_supervisions` (`SC:199,646-649`) vs per-slot `SemaphoreSlim Gate` (`PSM:765,138,463`) | Two serialization points for one lifecycle; neither can prove ordering against the other. | C2 | M | C2-002 | 1 |
| C2-007 | Ports | Two retry counters: `SC:926,963,970` (persisted, reaches UI/database) vs `PSM:780,282,387` `FailedAttempts` (reaches the transport at `PSM:416`) | Two attempt counts in different units with different reset conditions; the number the operator sees is not the number the transport used. | C2 | M | C2-002 | 1 |
| C2-008 | Ports | Six cancellation mechanisms: `SC._sessionCts` (`SC:203,614,643,786,819-820`, linked at `SC:1283`) and `PSM._disposalCts` (`PSM:40,129-132,553-554`) plus five ad-hoc deadlines | One lifecycle governed by six token trees; a leak or a premature cancel has six possible causes. | C2 | M | C2-002 | 1 |
| C2-009 | Ports | Two restart sweeps returning the same type: `SC.StopCoreAsync` (`SC:783-892`) and `PSM.StopAllAsync` (`PSM:181-197`); duplicated naming `SC.ForgetAsync`/`ForgetPortAsync`/`PSM.RemoveAsync`, `SC.StopPortAsync`/`PSM.StopAsync` | Same operation, two implementations, two names; a fix to one does not reach the other. | C2 | M | C2-002 | 1 |
| C2-010 | Platform | `MainActivity.cs:526` `RequestPermissions` in `RequestPermissionsAndWaitAsync`, outside `PermissionRequestQueue`'s `SemaphoreSlim` gate; `MainActivity.cs:762` in `ActivityPromptHost.Show`, inside it. The queue documents the invariant it is bypassing at `PermissionRequestQueue.cs:18-28`; the exemption is authorized by the comment at `AndroidPermissionService.cs:224-225` | Location and background location can be prompted while a queued prompt is open. The platform shows one dialog at a time and answers on one global callback, so an answer can settle the wrong waiter — the exact race the queue exists to prevent. | C2 | M | — | 2 |
| C2-011 | Platform | `MainActivity.cs:90` `public static event Action<int, string[], Permission[]>? OnPermissionResult`; consumed only by `MainActivity.cs:510-527`; raised at `:718` | A process-global multicast event on an `Activity` class as a completion mechanism. Any activity instance's result reaches any listener; lifetime is the process, not the activity. | C2 | M | C2-010 | 2 |
| C2-012 | Platform | `AetherAprs.Android/Services/Bluetooth/BluetoothPermissionHelper.cs:64-108` → `BluetoothPermissionDecision.Classify:51-63`, reached from `BluetoothKissPreamble.cs:103-123`; parallel path `AndroidPermissionService.RequestAsync:37-80` → `PermissionRequestPolicy.Evaluate:31-57` | Bluetooth has a second decision function. It returns a thrown exception (`TimeoutException` `:104`, `UnauthorizedAccessException` `:106`) instead of a `PermissionRequestResult`, never records `_promptedKinds` (`AndroidPermissionService.cs:28,73`), and never reports to `IPermissionAttentionReporter`. A permanent denial found here is not remembered as permanent. | C2 | M | — | 2 |
| C2-013 | Platform | Grant read written 7×: `AndroidPermissionService.cs:144-157`, `BluetoothPermissionHelper.cs:41-46`, `MainActivity.cs:105-108`, `:135-142`, `:169-172`, `:417-424`, `:464-473`. Rationale read 5×: `AndroidPermissionService.cs:230-243`, `MainActivity.cs:115`, `:149-150`, `:431-432`, `:478-479` | One question answered by seven readers; a new manifest permission must be added in seven places and nothing fails if one is missed. | C2 | M | C2-012 | 2 |
| C2-014 | Platform | `MainActivity.cs:734-741` `PermissionKind → AndroidPermission` with `_ => BackgroundLocation` | A new `PermissionKind` is silently telemetered as background location. | C2/T6 | S | — | 2 |
| C2-015 | Platform | `KeepAliveService.cs:37-38,266-286` (core machine) vs `AetherAprs.Android/Services/Platform/AndroidForegroundService.cs:59-63,451-457` (string broadcast) vs `:502-504,644-666` (adapter mirror) | Three owners of "is the keep-alive service running". One transition is telemetered 2–3× (`:555`+`:84`, `:292`+`:659`, `:100`+`:640`+`:664`), so telemetry cannot be used to count transitions. | C2 | M | — | 8 |
| C2-016 | Platform | `ForegroundServiceType.None means ConnectedDevice` implemented twice (`AndroidForegroundService.cs:519-521` and `:411-413`) against the contract in `IForegroundService.cs:18-23`; `SupportedTypes` hardcoded at `:72-73` while core derives the bitmask at `KeepAliveService.cs:288-303` | A core doc contract with two independent implementations; the hardcoded mask and the derived mask can diverge per platform level. | C2/T8 | S | C2-015 | 8 |
| C2-017 | Platform | `AppDataDirProviderService` exists twice with the same type name and interface: `AetherAprs/Services/Platform/AppDataDirProviderService.cs:13-23` and `AetherAprs.Android/Services/Platform/AppDataDirProviderService.cs:15-62` | Two answers to "where is the app data directory" for one app. | C2/S8 | S | — | 2 |
| C2-018 | Configuration | `IPortTypeSettings` + `[JsonDerivedType]` (`Configuration/PortConfig.cs:84-87`) vs `KissTransportKind` (`Transports/Kiss/KissConnectionProgress.cs:17-30`) vs `PortRecord.Type`/`KissSettingsRecord.Transport` strings (`Data/Mappers/PortRecordMapper.cs:75,87,100,107-109,147,162,167,212,217,226`) vs `PortTypeDisplayName` (`Configuration/PortTypeDisplayName.cs:28-99`) vs `EnumDisplayConverter` reverse map (`Converters/UI/EnumDisplayConverter.cs:63-69`) | Five encodings of one closed set, one of them a `typeof` switch and one a reverse map from localized text. | C2/S1 | L | — | 3 |
| C2-019 | Configuration | `PortRecordMapper.cs:134-139` `default: record.Type = null`; `PortTypeDisplayName.cs:86-99` `DefaultNameTemplate` returns `"DefaultKissPortName"` for everything but AprsIs/Afsk, after a comment at `:79-84` claiming the bug was fixed; `EnumDisplayConverter.cs:63-69` `_ => null` | A fourth port type compiles cleanly, persists `null` (unreadable on next load), and is named "KISS Port n". The comment asserts a fix the code does not contain. | C2/T6 | M | C2-018 | 3 |
| C2-020 | Data | `AprsPacket` hierarchy (13 types) vs `PacketTypes` 12 string constants (`Data/Mappers/PacketRecordMapper.cs:20-34`) vs `PacketRecord.PacketType` column (`Data/Entities/PacketRecord.cs:61`, `AppDbContext.cs:150`) | Three homes for packet kind; the column is a string with max length 16 and no enum. | C2/S1 | M | — | 4 |
| C2-021 | Data | `PacketRecordMapper.cs:56` `_ => PacketTypes.Unknown`, `:372-380` `_ => new UnknownPacket`, every arm guarded by `when record.X is not null`, `:394-403` `catch (Exception) { LogWarning; return null; }` | A stored packet whose owned record is missing silently becomes `UnknownPacket`; a parse failure becomes a missing packet via a nullable return. Both hide corruption instead of reporting it. | C2/S5 | M | C2-020 | 4 |
| C2-022 | Messaging | Six identity comparisons: `MessageService.cs:563` (upper invariant), `:567-568,577,585` (Base only, `Ordinal`), `:683` (`cached.Peer.Equals`), `:649,782,1056,1105,1145` (`AprsAddress.Equals`), `MessageTemplateService.cs:152` (`Base ==`), `ReceivedBeaconsMapLayerService.cs:99,650-653` (`HashSet<string>` OrdinalIgnoreCase) | "Is this callsign me?" has six answers. Dedup keys the full address (`:1167`) while the "for me" test ignores SSID (`:567`), so duplicates from `N0CALL-1`/`N0CALL-2` are not deduplicated and a valid ACK from `N0CALL-2` for a message to `N0CALL-1` is rejected (`:683`). | C2 | M | — | 5 |
| C2-023 | Messaging | `MessageDelivery.IsOpen => Queued or Pending` (`Models/Messaging/MessageDelivery.cs:72-73`) vs four hand-written SQL copies (`Data/Messaging/OutboxMessageStore.cs:227-229,281-283,351-352,388-390`) vs `StoredMessage.IsCancelable` (`:80-84`, includes transient `Sending`, requires a LogicalId) | "May this message still change?" has three answers. The UI can offer a cancel the store refuses, or refuse one it would allow. | C2/T4 | M | C2-022 | 6 |
| C2-024 | Messaging | `OutboxMessageStore.cs:102` `AttemptCount++`; `MessageService.cs:1292` and `:1335` `RetryCount = max(0, AttemptCount - 1)`; `:854` live `RetryCount++`; `StoredMessage.cs:114-117` display `RetryCount + 1, MaxRetries + 1` | Four encodings of one integer; off-by-one drift between what is stored, what is retried and what is shown. | C2 | S | C2-023 | 6 |
| C2-025 | Messaging | Delivery legality guarded twice: store via `IsOpen` (`OutboxMessageStore.cs:97,122,160,187,209`) and service via `TryFire`/`AdoptOutcome` (`MessageService.cs:436,450,473,831`) then trusts the durable outcome (`:469-475`); `:987-989` uses the **throwing** `Fire` inside a lock, contained only by `catch` at `:1000` | Two owners of the state machine. The throwing transition inside a lock is one missed catch away from a crashed send loop. | C2 | M | C2-023 | 6 |
| C2-026 | Messaging | Expiry driven twice: `MessageService.ExpireOutboxAsync` on every retry tick (`:916-920`) and `SweepAsync → ExpireAsync` from `DatabaseMaintenanceWorker.cs:175-176` | Two independent drivers with two notions of "as of"; expiry can fire twice or in either order. | C2 | S | C2-023 | 6 |
| C2-027 | Messaging | Template expansion implemented twice: `MessageTemplateService.Apply`/`GetPlaceholderNames` (`IMessageTemplateService.cs:59,68`; impl `:100-143`) has **zero production callers**; `MessageTemplateDialogViewModel.ApplyTemplate` (`:206-217`) is the live copy, using `TryGetValue` OrdinalIgnoreCase vs a manual `foreach` with OrdinalIgnoreCase | The tested implementation is not the shipped one. The two copies can drift and only the shipped one matters. | C2/S7 | M | — | 6 |
| C2-028 | Messaging | `MessageService.GetBackoff` (`:507-511`, un-jittered exponential) vs `SessionCoordinator.CalculateBackoff` (`:1009-1018`, jittered, 1 s→5 min) vs `BeaconService.tTransmissionRetryBackoffSeconds = 30` flat (`:230`); `PSM` has a counter and no backoff (`:282,387`) | Three retry policies for one system. Only one has jitter; none can be tuned together. | C2 | M | — | 6 |
| C2-029 | Configuration | `AppSettingsDocument` mirrors `AppSettings` 1:1; `AprsSettingsDocument` mirrors `AprsSettings` 26:26; `MapSettingsDocument` 2:2; `SettingsViewModel.cs:212-243` is a third 27-line mirror, all hand-maintained | Two graphs plus a manual copy with no compiler link. Drift is invisible until a setting stops persisting. | C2/T4 | L | — | 7 |
| C2-030 | Configuration | `[JsonPropertyName("SymbolTableCharacter")]` present on both graphs (`Configuration/AprsSettings.cs:61,71,82` and `Settings/AprsSettingsDocument.cs:37,44,51`) but unreachable — binding uses `IConfiguration.Bind` on CLR names (`ConfigurationService.cs:231-234`); save writes `Aprs:SymbolTableCharacter`, load binds `Aprs:SymbolTable`; `LegacySymbolKeyNormalizer.cs:32-46,96,124` repairs it on every load | Permanent drift, repaired by a normalizer that runs on every load forever. The attribute is dead code that advertises a behaviour the build does not have. | C2 | M | C2-029 | 7 |
| C2-031 | Configuration | Port rules exist twice: throwing property setters (`PortConfig.cs:126-131,141-148,159-166,242-248,259-265,277-284,296-303,314-321`; `KissTransportSettings.cs:41-49,57-65`) and `AddEditPortViewModel.TryValidate*` (`:685-844`) | 9 of 17 rules duplicated, 8 exist **only** in the ViewModel, so any second writer of `PortConfig` bypasses them. One duplicated rule has a dead branch: `:812-816` rejects blank `TcpHost` while `:918` substitutes `DefaultHost`, unreachable through `SaveAsync`. | C2/T8 | M | C2-018 | 7 |
| C2-032 | Transmission | Fix-usability decided twice: `Services/Transmission/BeaconTransmissionService.cs:137-165` (+ `:85` `MaximumFixAge`, `:88` `MaximumAccuracyMeters`) vs `Services/Location/LocationCoordinator.cs:42` `IsFreshAt`, `:144-149` accuracy→null | A beacon can transmit a fix the map would reject, or withhold one the map would show. | C2 | M | — | 7 |
| C2-033 | Data | Three write stories for one SQLite file: `Data/SqliteRuntimeWriter.cs` bounded channel (`:72-76`) **plus** a second gate `lock (_gate)` (`:106,148,188`); `SessionStateWriter` own bounded channel (`:47-52`, capacity 1, `DropOldest`) with its own coalescing loop (`:121-152`); `AppSavedDataInitializer` writing outside both (`db.Database.Migrate()` `:105`, `db.SaveChanges()` `:192`) while `SqliteRuntimeWriter.cs:21` claims it serializes typed persistence | Three serialization stories; `SingleWriter` is left false. The documented invariant is not the enforced one. | C2 | M | — | 6 |
| C2-034 | Platform | `MainActivity.Instance` read at 7 sites in 4 files (`AndroidPermissionService.cs:43,87,117,171`, `LocationService.cs:79`, `AndroidForegroundService.cs:363`, `BluetoothPermissionHelper.cs:73`) | The `Activity` is an ambient service locator for every adapter. This is what makes C2-010 and C2-012 possible. | C2/S6 | S | — | 2 |

---

## 2. Typing-law findings

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| T2-001 | Configuration | `KissTransportKind` (`Transports/Kiss/KissConnectionProgress.cs:17-30`) has no explicit numeric values and `KissTransportKindResolver.FromSettings` ends `_ => Unknown` (`:294-304`) | Reordering members changes no stored value today but nothing prevents it; a new transport is absorbed by `Unknown`. | T2/T6 | S | — | 3 |
| T2-002 | Ports | `PortSessionState` (`SC:28-34`) persisted via `PortSessionStateRecord.State` (`SessionStateStore:119` write, `:103` read), no explicit numeric values | An inserted member changes every stored port's state. | T2 | S | C2-002 | 1 |
| T2-003 | Ports | `SessionLifecycleState` (`SC:19-26`) persisted as `SessionStateRecord.State`, no explicit numeric values | Same as T2-002 for the session row. | T2 | S | C2-002 | 1 |
| T2-004 | Beaconing | `BeaconQueueStatus` (`IBeaconTransmitQueue.cs:15-23`) persisted in `BeaconOutboxRecord.cs:42`, no explicit numeric values | Queued beacon statuses change meaning on a reorder. | T2 | S | — | 8 |
| T2-005 | Models | `PositionFormat` (`Models/Aprs/PositionFormat.cs:10-28`) persisted in settings (by name), stored as an implicit int in `PacketRecord.cs:142`, **and** selects the wire format | Two storage encodings and a wire meaning for one enum, with no explicit values and no mapping test. | T2 | M | C2-020 | 4 |
| T2-006 | Support | `DiagnosticSeverity` (`DiagnosticEvents.cs:12-17`) is written as `(int)` into the shipped support report (`RedactedSupportReportService.cs:120`) | A severity integer in a report the operator sends out of the app; a reorder silently relabels every entry. | T2 | S | — | 10 |
| T2-007 | Cross-cutting | 20 further persisted/transmitted enums declare no explicit numeric values: `StorageHealthLevel`, `KeepAliveReason`, `KeepAliveState`, `AndroidActivityState`, `AndroidForegroundState`, `AndroidTransportState`, `AndroidPermission`, `AudioRouteKind`, `AudioTransmitBlockReason`, `AudioTransmitState`, `GattWriteOutcome`, `PermissionKind`, `PermissionOutcome`, `PermissionPromptResult`, `GrantStatus`, `LocalDataCategory`, `MapTileSourceFallbackReason`, `TilePackageFault`, `BluetoothAdvertisementPublishResult`, `LocationTrackingStart`, `WakeLeaseDecision`, `OutboxTransitionOutcome`, `DeliveryTrigger`, `BroadcastFailure` | Every one is a stored or reported value whose meaning depends on declaration order. | T2 | M | — | 10 |
| T2-008 | Tests | No test asserts any persisted enum's numeric mapping (`Enum.GetValues` appears 3× in tests, none a mapping assertion; `Enum.IsDefined` never appears) | T2 has no mechanical teeth. A reorder passes the whole suite. | T2 | S | T2-001…007 | 10 |
| T3-001 | Models | No `Latitude`, `Longitude`, `Speed`, `Course`, `Frequency`, `BaudRate`, `PortId` value types. Positions travel as `Geo.Coordinate` (`Models/Aprs/Packets/PositionPacketBase.cs:20`) or bare `double`; `double? Course/Speed/Altitude` + `int Precision` (`:35,40,45,50`) | Domain quantities are primitives across method boundaries; a lat/lon swap, a Hz/kHz mix and a baud/bit-rate mix all compile. | T3 | L | — | 10 |
| T3-002 | Messaging | Magic 67 (max message bytes) as three named constants (`MessageService.cs:34`, `MessageTemplateService.cs:30`, `BulletinService.cs:39`) and twice as prose (`MessageService.cs:234`, `BulletinService.cs:68`) | Five homes for one protocol limit. | T3 | S | — | 6 |
| T3-003 | APRS | Base callsign + resolver pair copy-pasted 4×: `MessageService.cs:359-360,523-524`, `BulletinService.cs:95-96`, `ObjectService.cs:114-115`, `BeaconTransmissionService.cs:421-422` | Four chances for one of them to use a different callsign source. | T3 | S | — | 5 |
| T5-001 | ViewModels | `AddEditPortViewModel.cs` dispatches on `typeof(...)` at 24 sites (e.g. `:866-872,879-896,914-953`) and throws `InvalidOperationException($"Unsupported KISS transport type '...'")` at `:956` | Runtime type dispatch in a ViewModel; an unsupported transport is a crash, not a state. | T5/T6 | L | C2-018 | 9 |
| T6-001 | Configuration | `PortTypeDisplayName.DefaultNameTemplate` (`:86-99`) and `ForType` (`:28-66`) both end in a catch-all | A new type is silently named "KISS" rather than failing to compile. | T6 | S | C2-018 | 3 |
| T6-002 | Platform | `PermissionKind → AndroidPermission` `_ => BackgroundLocation` (`MainActivity.cs:734-741`); `HasRationale` `_ => false` (`AndroidPermissionService.cs:242`); `Read` `_ => false` (`:156`); `PromptAsync` `_ => Abandoned` (`:211`) | Four catch-alls over one enum; a new kind is silently unsupported in four different ways. | T6 | S | — | 2 |
| T7-001 | Cross-cutting | Unjustified null-forgiving: `BeaconTransmissionService.cs:244,333`; `LocationCoordinator.cs:341`; `ApplicationStartup.cs:103,113,221`; `ViewModelBase.cs:73`; `MapViewModel.cs:92,94`; `ObjectDetailsViewModel.cs:185,201`; `DownloadOfflineMapViewModel.cs:231` (`region = default!`) | Nullability is not total; each `!` hides a state that should be impossible or handled. | T7 | S | — | 10 |

---

## 3. Smell findings

### S1 — stringly-typed discriminators

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S1-001 | Data | `PortRecordMapper.cs:147,162,167` switch on `"aprs-is"/"kiss"/"afsk"`; `:212,217,226` on `"tcp"/"bt-spp"/"ble"` | Covered by C2-018; the mapper is the intended single home once the enums exist. | S1 | M | C2-018 | 3 |
| S1-002 | Data | `PacketTypes` 12 constants (`PacketRecordMapper.cs:20-34`) | Covered by C2-020. | S1 | M | C2-020 | 4 |
| S1-003 | ViewModels | `PacketDetailsViewModel.cs:309-324` switches on stored discriminator strings `"Position"`/`"Message"`/`"Object"` | A ViewModel reads the persisted discriminator directly, so a mapper change breaks a view silently. | S1 | S | C2-020 | 9 |
| S1-004 | UI | `ReceivedBeaconsMapLayerService.cs:637,705,706,754,759` string-keyed feature bags (`["Pinned"]`, `["Cluster"]`, `["Count"]`, `["Callsign"]`, `["ObjectName"]`) | Map state carried in untyped bags; a typo is a silently missing marker. | S1/T4 | M | — | 9 |
| S1-005 | UI | `TemplateFieldViewModel.cs:32` builds a resource key by concatenation `$"TemplateField_{Name}"` | A localization key that the resource suite cannot see, so a missing translation is a runtime miss. | S1 | S | — | 9 |
| S1-006 | Configuration | Port settings strings survive in `EnumDisplayConverter.cs:63-69` as a reverse map from localized display text **and** hardcoded English | Localization and type identity are coupled; a translation edit breaks port editing. | S1 | S | C2-018 | 3 |
| S1-007 | Android | `"STOP_FOREGROUND"` declared twice in one file (`AndroidForegroundService.cs:48` and `:495`); `"MainDialogHost"` literal twice (`MainActivity.cs:559,561`) while core owns the constant (`DialogHostConfirmationService.cs:23`) | Duplicated protocol constants; one edit misses one copy. | S1 | S | — | 8 |

### S2 — god files

Line counts are physical. "Reasons to change" is the finding; the count is only the proxy.

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S2-001 | Ports | `Services/Ports/SessionCoordinator.cs` 1333 lines, 12 reasons to change, and **7 top-level types in one file** (2 enums, 2 records, 1 EventArgs, 3 interfaces) | Lifecycle, retry, backoff, persistence, telemetry and three interfaces in one file; also violates one-primary-type-per-file. | S2 | L | C2-001…009 | 9 |
| S2-002 | Messaging | `Services/Messaging/MessageService.cs` 1407 lines, 11 reasons (outbox, templates, retry, formatting, history load, ACK matching) | The largest file owns the most concurrency; every messaging change lands here. | S2 | L | C2-022…028 | 9 |
| S2-003 | Modems | `Modems/Aprs/AprsInfoFieldParser.cs` 1335 lines, 13 field grammars, 23 private statics | Thirteen grammars in one class; a fix to one field can break a neighbour. | S2/S3 | L | — | 9 |
| S2-004 | ViewModels | `ViewModels/Pages/AddEditPortViewModel.cs` 971 lines; transport/type dispatch is lines 542–957 (416 lines = 43% of the file) | Form state, validation, persistence, BLE scanning and three unrelated port types in one ViewModel. | S2 | L | C2-018, T5-001 | 9 |
| S2-005 | UI | `Services/UI/ReceivedBeaconsMapLayerService.cs` 857 lines, 8 reasons (layer construction, subscription lifecycle, rebuild concurrency, querying, decoding, trail geometry, clustering, selection) | Eight independent reasons to change; also an injected `IPortService` that is never read after `:124`. | S2/S7 | L | — | 9 |
| S2-006 | Ports | `Services/Ports/PortSessionManager.cs` 703 lines, 7 reasons, 8 `catch (Exception` | The mechanism half of C2-001; splitting before the semantic fix would spread the contradiction. | S2 | M | C2-001 | 9 |
| S2-007 | Configuration | `Services/Configuration/ConfigurationService.cs` 704 lines, 11 reasons, 5 dictionaries, 7 `catch (Exception` | Load, save, migrate, bind, path resolution and legacy repair in one service. | S2 | L | C2-029, C2-030 | 9 |
| S2-008 | Configuration | `Configuration/Settings/SettingsValidation.cs` 406 lines, 16 constants, 20 methods across 8 unrelated concepts, plus `System.IO` | The god validator; see C2-031. | S2/S3 | M | C2-031 | 9 |
| S2-009 | Transmission | `Services/Transmission/BeaconTransmissionService.cs` 603 lines, 9 reasons, 7 `catch (Exception` | Transmission, fix policy, formatting and retry in one service. | S2 | M | C2-032 | 9 |
| S2-010 | Data | `Data/SqliteRuntimeWriter.cs` 485 lines: bounded channel **and** a second `lock (_gate)` serializer | Two serialization mechanisms in one type; see C2-033. | S2 | M | C2-033 | 6 |
| S2-011 | Android | `AetherAprs.Android/MainActivity.cs` 772 lines, 13 reasons; `AndroidForegroundService.cs` 700 lines with **two types in one file** (`:42-488`, `:493-699`); `BluetoothLeGattDuplexStream.cs` 844 lines | Android heads mix lifecycle, permissions, prompts and I/O. | S2/S8 | L | C2-010…017 | 9 |

### S3 — static helper sprawl

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S3-001 | Modems | `AprsInfoFieldParser` 23 private statics; `AprsInfoFieldSerializer` 18 | Grammar and formatting as free statics; see S2-003. | S3 | L | — | 9 |
| S3-002 | Configuration | `BeaconConfigValidation` 19 statics (`:69` duplicates the 43-char comment limit from `SettingsValidation.cs:100`); `SettingsValidation` 15 | One concept validated by two static collections in two files. | S3 | M | C2-031 | 7 |
| S3-003 | Data | `PacketQueryService` 14 statics; `PortRecordMapper` 9; `AprsIsFilter` 9; `AprsUnits` 9; `DigipeatPolicy` 8 | Rule-owning statics outside the type that owns the concept. | S3 | M | C2-020 | 9 |
| S3-004 | Beaconing | `BeaconConfig.Validate` does not exist; the entry point is `BeaconConfig.EnsureValid()` (`BeaconConfig.cs:139`) and the rule set is restated as UI strings in `DynamicBeaconingViewModel.cs:465-553` | Beacon rules exist as validation code **and** as ViewModel strings; the two can disagree. | S3/C2 | M | — | 7 |

### S4 — dictionaries as models

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S4-001 | Data | `IPacketQueryService.cs:40,49` returns `Task<IReadOnlyDictionary<string, PacketRecord>>` keyed by computed `Source.Text`; impl `:38-68`; `ByCallsign` `:443-444` `ToDictionary` throws on duplicate keys | Explicitly forbidden by `AGENTS.md`. A duplicate callsign makes the query throw; the key is a computed string, not an identifier. | S4/T4 | M | C2-022 | 5 |
| S4-002 | Messaging | `MessageTemplate.FieldDefaults` (`MessageTemplate.cs:33-34`) reaches the ViewModel (`MessageTemplateDialogViewModel.cs:126`); `MessageTemplateDocument.FieldDefaults` is a mutable `Dictionary<string,string>` copied at `:28`; a values dictionary crosses a method boundary (`:164`, `:206`); `MessageService.threadsByPeer` (`:1244`, parameter `:1381`) keyed by `peer.ToString()` | Dictionaries used as models across service boundaries; the record exposes `IReadOnlyDictionary` while the document exposes a mutable one. | S4/T4 | M | — | 6 |
| S4-003 | UI | `MbTilesTileSource` 5 dictionary sites (`:62,121,134,178,181,188,213`) | Tile metadata as string maps; a typo is a silent default. | S4 | M | — | 9 |
| S4-004 | Configuration | `ConfigurationService` 5 dictionary sites (`:101,188,208,213,247`); migrations operate on `IDictionary<string,string?>` (`SettingsMigrationPipeline.cs:34,67,82`) with hardcoded keys (`LegacySymbolKeyNormalizer.cs:32-45`; `"MessageTemplates:Templates"` at `Aprs2sotaCommandTemplatesMigration.cs:32` and `ConfigurationService.cs:195,199`) | Settings traversed as string maps, with the key literals duplicated outside the mapper. | S4/T4 | M | C2-029 | 7 |

### S5 — swallowed exceptions

Solution-wide `catch (Exception` count: **172 across 77 files** (142 in `AetherAprs/`, 32 in `AetherAprs.Android/`). The findings below are the ones with no recovery and no domain result.

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S5-001 | ViewModels | Three fully swallowing catches: `DynamicBeaconingViewModel.cs:235`, `SupportViewModel.cs:100`, `SymbolSelectorViewModel.cs:107` (bare catch, comment only, no log, no user surface) | A failure the operator can see nothing about. | S5 | S | — | 10 |
| S5-002 | UI | `ReceivedBeaconsMapLayerService.cs:436` logs and drops an entire rebuild | The map silently stops updating; the only trace is a log line. | S5 | S | — | 9 |
| S5-003 | Ports | 8 sites each in `PortSessionManager` and `SessionCoordinator`; `BeaconTransmissionService` 7; `SqliteRuntimeWriter` 7; `ConfigurationService` 7; `MessageService` 5; `LocationTrackingService` 5; `PacketStorageService` 4; `AndroidForegroundService` 4; `MainActivity` 4 | Each is either a specific recoverable failure that should say what it recovers from, or a broken system logged as a warning. Concentrated exactly in the concurrency-heavy types. | S5 | L | C2-001, C2-033 | 9 |
| S5-004 | Data | `PacketRecordMapper.cs:394-403` catches, logs, **returns null** | A parse bug becomes a missing packet; nothing upstream can distinguish it from "no data". | S5/T7 | S | C2-020 | 4 |
| S5-005 | Configuration | `ConfigurationService.cs:236-241` `BindSection` swallows a whole section on any bind exception; `:260-266` logs the **raw value** per key | One bad key discards the whole section, and the logger records operator data. | S5 | M | C2-029 | 7 |

### S6 — service-locator residue

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S6-001 | Android | `MainActivity.Instance` at 7 sites in 4 files (see C2-034) | The `Activity` as an ambient locator; the root cause of the two-path permission bug. | S6/C2 | S | — | 2 |
| S6-002 | Android | `MainActivity.cs:275,288` `app.ServiceProvider.GetService<T>()` inside `RecheckPermissionGrants` | Resolution in an `Activity` lifecycle callback rather than constructor injection. A012 exists and does not catch `GetService`. | S6/A012 | S | — | 2 |

### S7 — speculative generality and dead code

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S7-001 | Messaging | `MessageService.InitializeAsync` has no production call site (`StartupStepFactory` declares 10 steps, none touches `IMessageService`), so `LoadMessagesAsync` (`:1204-1378`) never runs | 174 lines of shipped, dead history-loading code. | S7 | M | — | 6 |
| S7-002 | Messaging | `IMessageCommands.MessageCommitted` has no production subscriber (fan-out `MessageService.cs:429-448` exists for tests) | An event that only tests observe. | S7 | S | — | 6 |
| S7-003 | Messaging | `IMessageTemplateService.Apply`/`GetPlaceholderNames`/`GetByName` have no production caller (see C2-027) | The tested implementation is dead; the shipped one is untested. | S7 | M | C2-027 | 6 |
| S7-004 | Ports | `PortSessionManager.RunningPortIds` + `TrackedPortCount` unread; `PortSession.CanFire`/`PermittedTriggers`/`Fire` unused (only `TryFire` is); `DefaultSendDrainTimeout` default never overridden | Dead projections that keep the "second owner" illusion alive; deleting them is part of slice 1. | S7 | S | C2-002 | 1 |
| S7-005 | Ports | The same two counters declared on both `IDigipeaterService.cs:76,80` and `IDigipeatRouter.cs:90,94` | One fact on two interfaces. | S7 | S | — | 9 |
| S7-006 | Ports | `DigipeatDecisionLog.GetCounts()` unread | Dead API. | S7 | S | — | 9 |
| S7-007 | Cross-cutting | One implementation **and** one caller: `IBeaconTransmissionService`, `IBeaconStateStore`, `IStorageHealthMonitor`, `IDatabaseMaintenanceWorker`, `ISupportReportBuilder`, `IApplicationStartup`, `IPermissionGrantRechecker`, `IPermissionPromptHost`, `IPortPermissionPrompter`, `IBluetoothLeChunkWriter`, `IMapTileSourceService`, `IOfflineTilePackageDownloader` (12) | Each is an interface that earns nothing. Note `IPermissionPromptHost` is the seam that must survive slice 2; the rest are deletable. | S7 | M | — | 10 |
| S7-008 | Android | Two identical stub shapes: `UnsupportedBluetoothLeScanner.cs:15-22` and `UnsupportedBluetoothClassicDeviceProvider.cs:15-22` | One idea, two types. | S7 | S | — | 9 |
| S7-009 | Data | `SerializedWorkQueue` has one construction site (`MessageService.cs:64,136`) while `DatabaseMaintenanceWorker.cs:197-220` and `StorageHealthMonitor.cs:181-218` hand-roll the same loop | A helper for one caller, and two copies of it elsewhere. | S7 | M | — | 9 |

### S8 — duplicate logic across core and Android

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S8-001 | Platform | `AppDataDirProviderService` twice, same name and interface (core `:13-23`, Android `:15-62`) | Two answers for one path. | S8 | S | — | 2 |
| S8-002 | Platform | Location OR-rule three times: `AndroidPermissionService.cs:150-152`, `Services/Platform/LocationService.cs:140-142`, `MainActivity.cs:424` | One platform rule, three implementations. | S8 | S | — | 2 |
| S8-003 | Platform | Grant re-check logged twice: `PermissionGrantTracker.cs:76-85` and `MainActivity.cs:286-295` | One transition, two log lines; counters cannot be reconciled. | S8 | S | — | 2 |
| S8-004 | Platform | Battery-exemption read outside the permission adapter: `AndroidForegroundService.cs:157-178` | The service decides a permission fact that belongs to the gateway. | S8 | S | C2-015 | 8 |
| S8-005 | Bluetooth | `BluetoothDeviceAddress` validated only in Android (`Services/Bluetooth/BluetoothDeviceAddress.cs:24-77`) while core persists raw `DeviceAddress` strings (`KissTransportSettings.cs:77,108`; `PortRecord.cs:99,106`; `AppDbContext.cs:123,128` max 64) | Core stores an unvalidated platform address. | S8/T3 | M | C2-018 | 3 |
| S8-006 | Transports | `BluetoothLeGattDuplexStream.cs:120-125` `Channel.CreateUnbounded<byte>` where the core precedent is bounded with drop accounting (`BluetoothAdvertisementBuffer.cs:58-64,78-85,107-116`) | An unbounded buffer on the Bluetooth read path; a slow consumer means unbounded memory. | S8/T1 | M | — | 8 |
| S8-007 | Platform | `44100` hardcoded 4× (`AudioStreamService.cs:32`, `AudioPlaybackService.cs:27`, `NoOpAudioStreamService.cs:16`, `NoOpAudioPlaybackService.cs:19`) while the interfaces only declare the property | Sample rate invented in four places. | S8/T3 | S | — | 10 |
| S8-008 | Platform | `appsettings.json` / `appsettings.Development.json` known at two sites with two independent `#if DEBUG` decisions (`Application.cs:78-81,114-117` vs `Factories/ServiceProviderFactory.cs:117-120`) | Configuration file discovery decided twice; a Debug build can load one and describe the other. | S8 | S | — | 10 |
| S8-009 | Platform | UI culture applied 3× (`Application.cs:94`, `MainActivity.cs:214`, `App.axaml.cs:167`) with `new AndroidUiCultureProvider()` at both Android sites | Three culture applications; order determines the winner. | S8 | S | — | 10 |
| S8-010 | Maps | Portable-Uri/OSM literals twice: `IMapTileDefaults.cs:43-44,35` vs `IOfflineTilePackageDownloader.cs:209,162` | Two sources for one tile URL. | S8 | S | — | 9 |
| S8-011 | Location | Fix-usability and freshness decided in two places (see C2-032); `LocationService.cs:44` `LastKnownMaxAgeSeconds = 120` + `:164-168` vs core `LocationCoordinator.TryGetFresh` `:323-335` | Android decides freshness that core also decides. | S8/C2 | M | C2-032 | 7 |

### Other

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S7-010 | Cross-cutting | 9 dangling issue-ID markers referencing a list not in the repo: `(M9)` `BeaconService.cs:264,441,540`; `(H3)` `LocationTrackingService.cs:135,276,308`; `(M7)` `KeyboardInsetsService.cs:48`; `(M6)` `BeaconConfig.cs:43`; `(M2)` `SymbolCode.cs:351`; `(M5)` `PacketRecordMapper.cs:17,41`; `(H4 fix)` `ConfigurationService.cs:649` | Comments referring to an external tracker that does not exist here. Either the finding is fixed or the marker is deleted. | S7 | S | — | 10 |
| S7-011 | Cross-cutting | Exactly one `TODO` in production (`Localization/LocExtension.cs:23`), zero `[Obsolete]`, zero `HACK`/`FIXME` | Good state; recorded so a later audit does not re-open it. | — | S | — | — |
| S7-012 | Android | 10 `#pragma warning disable` regions across 5 files (`CA1422` ×4, `CA1416` ×1, `CS8602` ×2, combined ×1) | Suppressions without expiry; `CS8602` ones hide the nullable state T7-001 describes. | T7 | S | — | 10 |
| S2-012 | UI | `Services/UI/ReceivedBeaconsMapLayerService.cs:86` injects `IPortService` and never reads it after `:124` | An injected dependency that proves nothing about the layer's responsibility. | S7 | S | S2-005 | 9 |

### S9 — presentational duplication

Added by the second pass; `docs/prompts/deslop.md` has no class for UI duplication. Explained in
`docs/audits/ui-and-async-review.md` §1.

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S9-001 | UI | `Behaviors/ScrollToFocusedControlBehavior.cs` is referenced only from `Views/Components/ScrollablePageContent.axaml:18-25`, which only `SettingsPage.axaml:39-459` uses; eight pages hand-roll `<ScrollViewer Classes="PageContent">` (`BulletinsPage:36`, `DynamicBeaconingPage:33`, `MessagesPage:29`, `MessageTemplatesPage:35`, `ObjectsPage:35`, `PortsPage:31`, `SupportPage:26`, plus `AddEditPortPage`) | The keyboard covers the focused field on every form page except Settings — including the longest form in the app. The behaviour that fixes it exists and is attached to a control almost nobody uses. | S9/S7 | S | — | U1 |
| S9-002 | UI | `Styles/CardStyles.axaml:31-33` sets `ItemsControl.CardList` item spacing, but all five consumers define their own `ItemsPanelTemplate` (`BulletinsPage:50`+`:54`, `MessagesPage:36`+`:41`, `MessageTemplatesPage:44`+`:48`, `ObjectsPage:57`+`:61`, `PortsPage:37`+`:42`) | The shared style cannot take effect; editing it changes nothing. A convention that is advertised and dead is worse than none. | S9 | S | — | U6 |
| S9-003 | UI | The loading/empty/list triple hand-written per page with per-page property names: `BulletinsPage.axaml:39-51` (`IsLoading`, `IsBulletinsEmpty`, `HasBulletins`), `MessagesPage.axaml:33,38` (`HasConversations`), `MessageTemplatesPage.axaml:40,44` (`IsTemplatesEmpty`, `HasTemplates`), `ObjectsPage`, `PortsPage`, `PacketsPage` | Three mutually-exclusive booleans per page describing one list state, maintained by hand in each ViewModel, with no invariant that exactly one is true. The `EmptyState` *style* is shared (12 uses); the *state model* is not. | S9/T10 | M | — | U2 |
| S9-004 | UI | Converters declared in per-page `UserControl.Resources`, not `Application.Resources`: `AddEditPortPage.axaml:25-27` (3) and `SettingsPage.axaml` (5). `App.axaml` has none. | Nine declarations across two pages; each page instantiates its own converter, so a stateful or reconfigured converter is silently per-page, and a third page copies the pattern. | S9/S7 | S | — | U3 |
| S9-005 | UI | `Converters/UI/TypeNameToIsVisibleConverter.cs:13` compares `t.Name == name`; used to show whole form sections at `AddEditPortPage.axaml:104,136,171,184,231,266` | The view dispatches on a type *name*. Renaming or moving a settings type keeps the build green and makes a form section vanish. | S9/T5 | S | C2-018 | U4 |
| S9-006 | UI | Nine inline `<Style>` blocks re-declaring field metrics: `AddEditPortPage.axaml:30-39` (`TextBox`/`ComboBox` `MinHeight=48`), `DynamicBeaconingPage` (2), `ObjectEditorPage`, `DownloadOfflineMapPage`, `SettingsPage`, `AprsIsFilterBuilderComponent` | Touch-target height — the accessibility-critical value — asserted per page instead of once; a page omitting the block ships a 32 px field. | S9 | S | — | U8 |
| S9-007 | ViewModels | `ViewModels/Components/PortItemViewModel.cs:96,99,105,108` — `StatusIsConnected`, `StatusIsDegraded`, `StatusIsBusy` (= `!connected && !degraded`), `StatusIsStopped`; all four raised together at `:216-219`; plus `StatusText:60` | One closed set flattened into four booleans. Any new `PortSessionState` member presents as "busy". Four `OnPropertyChanged` calls for one state. | S9/T10/T6 | S | C2-005 | U5 |
| S9-008 | Views | Five copies of the "safe `async void`" idiom: `MessageTemplatesPage.axaml.cs:79,98`, `ConversationPage.axaml.cs:23`, `AprsSymbolPickerComponent.axaml.cs:105,149` — each a `try/catch` with a comment that an unhandled exception would crash the app | One pattern duplicated five times with no shared helper; a sixth handler written without the wrapper is a device-only crash. | S9/S3 | S | — | U7 |
| S9-009 | UI | Two components and two ViewModels for one flow: `MessageTemplateDialogComponent.axaml` (81) + `MessageTemplateDialogViewModel` (182); `MessageTemplateEditDialogComponent.axaml` (75) + `MessageTemplateEditViewModel` (165), with duplicated `NameError`/`DestinationError`/`BodyError` plumbing | Picking and editing a template are two steps of one flow implemented twice. | S9 | S | C2-027 | U9 |
| S9-010 | UI | 30 uses of `StringConverters.IsNotNullOrEmpty` as the visibility test for status and error text (`AddEditPortPage.axaml:154,157,165,209,244,284,318`; `ConversationPage.axaml:62,66,94`; `BulletinsPage.axaml:87`; `DownloadOfflineMapPage.axaml:113`) | Text presence doubles as boolean state, so "no error" and "empty error" are indistinguishable and no page can gate a control on "has error" without inspecting text. | S9/T10 | M | S9-003 | U2 |

### S10 — async and threading hazards

Added by the second pass. Explained in `docs/audits/ui-and-async-review.md` §3. The concurrency core
is healthy: no bare `TaskCompletionSource<T>()`, consistent `ConfigureAwait(false)`, no `Thread.Sleep`
or `.Result` in production outside the rows below. `SqliteRuntimeWriter`'s worker cannot be killed by a
command failure (both `IWriteCommand` implementations catch; `RecordDuration`/`Count` swallow by
design) — recorded so it is not re-opened.

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| S10-001 | Maps | `Data/MapTiles/DatabaseTileCache.cs:98-118` — synchronous `Find` calls `.GetAwaiter().GetResult()` on an EF Core query with `CancellationToken.None`, and `catch (Exception) → return null`. Registered as BruTile's sync `IPersistentCache<byte[]>` at `App.axaml.cs:182` | Blocks a thread-pool thread per tile on the map's fetch path, cannot be cancelled when the operator scrolls away, and a corrupt or locked database becomes "this tile is not cached" — permanently and silently. | S10/S5 | M | — | U10 |
| S10-002 | Transmission | `Services/Transmission/BeaconTransmissionService.cs:180` — `private async void OnBeaconRequested`, with `Strings.Format` and `ReportBeaconTransmissionResult` inside the `catch` | An exception in the handler or its `catch` escapes on the raising thread where nothing observes it; `StopAsync` cannot know a beacon is in flight. `async void` is a view idiom, not a service idiom. | S10/S5 | S | C2-028 | U11 |
| S10-003 | Location | `Services/Location/LocationTrackingService.cs:150-169` — `_ = Task.Run(async () => { await staleLoop; staleCancellation.Dispose(); })` | Untracked task owning a `CancellationTokenSource`. A throw from `Dispose` faults it with no observer, and the cancel→dispose ordering is decided by thread-pool scheduling although the comment claims a guarantee. | S10 | S | — | U12 |
| S10-004 | Android | `AetherAprs.Android/Services/Platform/AudioStreamService.cs:80` starts the capture loop with `Task.Run`; `:123` stops it with `captureTask?.GetAwaiter().GetResult()` | Stopping audio blocks its caller on a thread-pool task that may itself be waiting for the pool. | S10 | S | — | U13 |
| S10-005 | Android | 10 `#pragma warning disable` across 5 files (`CA1422` ×4, `CA1416` ×1, `CS8602` ×2, combined ×1), none with an expiry note | API-level guards suppressed instead of expressed; the `CS8602` ones are the nullable state in `T7-001`. | S10/T7 | S | — | U14 |

### Wiring

| ID | Area | Evidence | Symptom | Rule | Size | Depends on | Slice |
|---|---|---|---|---|---|---|---|
| W-001 | Factories | `Factories/ServiceProviderFactory.cs:334-335` sets `ValidateOnBuild = true` **and** `ValidateScopes = true`, but registrations are 99 singleton / 13 transient / **0 scoped** | `ValidateScopes` cannot fire by construction; half of the documented guard is inert, so lifetime discipline rests on review. `ValidateOnBuild` is real and does the work. | S6 | S | — | U15 |
| W-002 | Factories | 13 transients, all ViewModels (`:302-321`), each commented "fresh each time" | Correct as intent, but the implied rule — a transient ViewModel must never be captured by a singleton — is unwritten and unenforced, and `ValidateScopes` cannot report it. | S6/C2 | S | W-001 | U15 |

---

## 4. Slice order

Dependency-ordered. This order is the plan; it is not a severity ranking.

| Slice | Invariant restored | Closes |
|---|---|---|
| 1 | Capability liveness has one writer, and policy moves only on the fact it is told | C2-001…009, T2-002, T2-003, S7-004 |
| 2 | One question, one prompt path, one outcome type | C2-010…014, C2-017, C2-034, T6-002, S6-001, S6-002, S8-001, S8-002, S8-003 |
| 3 | One enum with explicit values, one mapper owning the strings, exhaustive switches | C2-018, C2-019, T2-001, T6-001, S1-001, S1-006, S8-005 |
| 4 | Packet kind is a value, not a nullable lookup | C2-020, C2-021, T2-005, S1-002, S5-004 |
| 5 | Callsign identity has one comparer and one explicit SSID policy | C2-022, T3-003, S4-001 |
| 6 | Delivery state has one predicate and one translation of it | C2-023…028, T3-002, S2-002, S2-010, S4-002, S7-001, S7-002, S7-003 |
| 7 | Every setting has one graph; validation lives with the concept | C2-029…032, S2-007, S2-008, S3-002, S3-004, S4-004, S5-005, S8-011 |
| 8 | Keep-alive has one state owner and one telemetry event per transition | C2-015, C2-016, T2-004, S1-007, S8-004, S8-006 |
| 9 | Responsibly-sized files, split by responsibility rather than length | S2-001, S2-003…006, S2-009, S2-011, S2-012, S3-001, S3-003, S4-003, S7-005, S7-006, S7-008, S7-009, S8-008, S8-010 |
| 10 | The typing law has mechanical teeth | T2-006, T2-007, T2-008, T3-001, T7-001, S5-001, S7-007, S7-010, S7-012, S8-007, S8-009 |

### UI, async and wiring slices

Independent of the table above except where noted; each is one sitting. Ordered so the cheapest
visible wins come first. Rationale per row is in `docs/audits/ui-and-async-review.md` §4.

| Slice | Invariant restored | Closes |
|---|---|---|
| U1 | One way for a page to scroll, so keyboard avoidance cannot be page-specific | S9-001 |
| U2 | One list state per list, not three booleans | S9-003, S9-010 |
| U3 | Converters are application resources | S9-004 |
| U4 | The view never dispatches on a type name (lands with slice 3) | S9-005 |
| U5 | A port presents one status | S9-007 |
| U6 | A shared style either takes effect or is deleted | S9-002 |
| U7 | One `SafeFireAndForget` boundary | S9-008 |
| U8 | One field-metric style block | S9-006 |
| U9 | One template-picking flow | S9-009 |
| U10 | A tile read is cancellable and a miss is distinguishable from a failure | S10-001 |
| U11 | No `async void` in a service | S10-002 |
| U12 | Loop retirement is awaited, not scheduled | S10-003 |
| U13 | Audio stop is awaited | S10-004 |
| U14 | Every suppression is expressed or dated | S10-005 |
| U15 | Lifetime discipline is enforced, not assumed | W-001, W-002 |

Two ordering constraints that are not negotiable:

- **Slice 3 precedes slice 9.** The god-file splits are moves; the typing fixes are reshapes. Moving
  code before reshaping it produces two files that still disagree and a diff nobody can review.
- **Slice 2 does not depend on slice 1** and may run first if the priority is the Bluetooth
  regression.
- **U4 depends on slice 3** (it needs the enum it dispatches on). Every other U row is independent of
  the numbered slices and can interleave between them.

---

## 4b. Seam test strategy

`docs/audits/seam-test-strategy.md` is the test plan for the seam class of defect: five reusable
patterns (agreement assertion, fault-injection ladder, single-flight trap, round-trip matrix,
composition walk), a register of ten seam test files, and the three tests to write first. It pairs with
the architecture rules below — the rules stop a second owner being *written*, the seam tests stop one
*behaving*.

The suite altitude split that motivates it: 3627 tests at the owner altitude, Phase B in progress with seam tests added. `PortServiceTransportFaultTests` constructs both real owners and asserts only the event payload, which is why `C2-001` passes today.

---

## 5. Enforcement proposal

Smell classes with more than two findings: `C2` (34), `S2` (12), `S3` (4), `S4` (4), `S5` (5),
`S7` (12), `S8` (11), `S9` (10), `S10` (5), `T2` (8), `T6` (2, folded into A022), `T7` (1,
analyzer), `W` (2, folded into the composition test). Each gets a gate.

### 5.1 Architecture rules (extend `ArchitectureBoundaryScanner.cs`)

| Rule | Forbids | Allowed in | Cleared by |
|---|---|---|---|
| `A020` | `"aprs-is"`, `"kiss"`, `"afsk"`, `"tcp"`, `"bt-spp"`, `"ble"` | `Data/Mappers/PortRecordMapper.cs` | slice 3 |
| `A021` | `Dictionary<string,` / `IReadOnlyDictionary<string,` in a return or parameter type | serialization edges, named per rule file | slices 5–7 |
| `A022` | `object`, `dynamic`, `Activator.CreateInstance`, `Type.GetType`, and `typeof(x) ==` as a behaviour switch | composition root, JSON contexts, mappers, `PortTypeDisplayName` | slice 3 |
| `A023` | `catch (Exception` with neither a rethrow nor a conversion to a domain result | named resilience owners | slice 10 |
| `A024` | production files above a stated line budget | files recorded here as legitimately large, with a reason | slice 9 |
| `A025` | `MainActivity.Instance` | one activity accessor | slice 2 |
| `A026` | `RequestPermissions(` | `ActivityPromptHost.Show` only | slice 2 |
| `A027` | `async void` in `Services/`, `Data/`, `Modems/`, `Transports/` | `Views/` only (a fifth `S9-008` copy is the exception, deleted in U7) | U7, U11 |
| `A028` | `GetAwaiter().GetResult()` and `.Wait(` in `Services/`, `Data/`, `Modems/`, `Transports/`, `AetherAprs.Android/Services/` | named synchronous boundaries, with a reason | U10, U13 |
| `A029` | `Classes="PageContent"` on a raw `ScrollViewer` | `Views/Components/ScrollablePageContent.axaml` only | U1 |
| `A030` | a converter declared in a page's `UserControl.Resources` | `App.axaml` only | U3 |

`A029` and `A030` are presentational versions of the same idea as `A020`: a convention that exists in
one file, enforced so a page cannot re-invent it. `A027`/`A028` are the async equivalents — they make
`S10-001`…`S10-004` impossible to reintroduce rather than merely fixed.

`A026` is the highest-value rule in this list: it is one symbol in one allowed file, and it makes the
two-path permission bug impossible to reintroduce — the class of defect a human review already missed
once. `A025` is its companion: the static `Instance` accessor and the static `OnPermissionResult`
event are what let the `Activity` become an ambient locator.

Each rule is written **before** the slice that satisfies it, following the existing
`ArchitectureBoundaryScannerTests` pattern (synthetic source in, violation id out), so the test fails
first and the rule is proven to bite. `ArchitectureBaseline.Entries` stays empty.

### 5.2 Analyzers (`.editorconfig`, raised one at a time with the slice that clears it)

- `CA1008` (enum has a zero value) — for the single `T2` slice, with a comment naming the slice.
- `CA1028` (enum storage type) — pins `int` for every persisted enum.
- `CA1002` (no `List<T>` in a public API) — accompanies `A021`.
- `CA1062` (validate arguments) — becomes meaningful once `T3-001` introduces value objects.
- `IDE0008` stays off (`var` is banned by house style). `AnalysisLevel` stays at `11.0-Recommended`.

### 5.3 Tests as the durable record

- A numeric-mapping test per persisted enum (`T2-008`): construct the enum, assert every member's
  stored value. Ten lines each; the only thing that fails when someone reorders six months later.
- A characterisation test per seam before its slice: "after a transport fault, the coordinator and
  the manager agree" (slice 1); "a denied, permanently-denied, abandoned and late-granted prompt each
  produce one outcome" (slice 2).
- The `PortType` mapping test and the exhaustive-switch compile check (slice 3).
- The seam register in `docs/audits/seam-test-strategy.md`: ten `*SeamTests.cs` files, five reusable
  patterns, and a mutation check per test (revert the fix, the test must fail).

The altitude split is the point: the suite has 3627 tests at the owner altitude, Phase B in progress with seam tests added. Rules `A020`–`A030` stop a second owner being *written*;
the seam tests stop one *behaving*.

---

## 6. Confirmation

- [x] Ground truth read: `AGENTS.md`, `docs/prompts/deslop.md`, `docs/adr/` (0001–0035),
      `AetherAprs.Tests/Architecture/` (all 22 files).
- [x] Work in flight checked: working tree clean, no branch folding.
- [x] Findings are mechanical: every row names a file, a line and a symbol.
- [x] Ledger ordered by dependency, not severity.
- [x] Enforcement proposed for every smell class with more than two findings.
- [x] Second pass complete: UI duplication, patterns, wiring and async/threading (§3 `S9`, `S10`,
      `Wiring`), explained in `docs/audits/ui-and-async-review.md`.
- [x] Seam test plan written: `docs/audits/seam-test-strategy.md`.
- [x] Phase B executing. T-001…T-034 committed; PortSessionSeamTests, PermissionSeamTests, DspWorkerSeamTests live.

## 7. Documents in this audit

| File | Contents |
|---|---|
| `docs/audits/architecture-review.md` | the semantic review: three seams, six diagrams, fact-ownership map, slice plan |
| `docs/audits/ui-and-async-review.md` | UI duplication, conventions, wiring, async and threading hazards |
| `docs/audits/seam-test-strategy.md` | five seam test patterns, ten-file register, the three tests to write first |
| `docs/audits/deslop-ledger.md` | this file — every finding as a row, ordered by dependency |

---

## 8. Closure log

One row per finding closed by a Phase 0 task, with the commit that closed it.

| ID | Closed in | Note |
|---|---|---|
| C2-001 | `6a7edbf` | `RaiseTransportFault` detaches the session and bumps the generation before it raises `TransportFaulted`; `AetherAprs.Tests/Seams/PortSessionSeamTests.cs` asserts the ordering and that the coordinator and manager agree the port is down. |
| C2-004 | `95acad9` | `PortSessionStartOutcome` is a closed enum with explicit values; `PortSessionStartResult` carries the outcome and the optional error, and `PortSessionController` treats `AlreadyRunning` as a failed connect. `PortSessionStartOutcomeTests` pins the numbers and the refusal semantics. |
| C2-003, C2-005 | `9fe4310` | `ISessionPortController.IsLive` reads the manager's `IsRunning`; `ReconnectLoopAsync` fires `Connected` only after that fact, and `ConnectOnceAsync` records and returns `FindStatus` instead of synthesising a status. `PortSessionSeamTests` covers both. |
| C2-002, C2-006 | `7745919` | `IPortSessionManager.GetLiveness` is the only liveness projection, and `PortSessionLiveness` adds the observable `Stopping` window. The coordinator's `PortSupervision` is replaced by a `PortLoop` lifecycle handle; the manager's per-slot gate is the only serialization point for a connect attempt. `EveryTransition_LeavesBothOwnersConsistent` drives start, stop, fault, reconnect, cancel and dispose, then asserts the two owners agree. |
| C2-007 | `7745919` | `SessionSlot.FailedAttempts` is deleted. `ISessionPortController.ConnectAsync` and `IPortSessionManager.StartAsync` carry the coordinator's attempt number to `KissConnectionContext`; the coordinator's `retryCount` is the only counter. Manager tests prove the attempt is forwarded and that a stop does not reset a caller-owned sequence. |
| C2-008 | `7745919` | The per-port loop token is a child of the session token, not an independent tree. The coordinator and `PortService` share one `SessionCoordinator.TeardownTimeout`, and the manager's disposal token remains the only transport-abort token. |
| C2-009 | `7745919` | `PortSessionManager.StopAllAsync` is deleted. `SessionCoordinator.StopCoreAsync` is the only sweep and the only producer of `PortSessionStopResult` for a sweep; the aggregate-failure test moved to `SessionCoordinatorTests`, and the manager's `DisposeAsync` test covers its own teardown. |
| S7-004 | `7745919` | `RunningPortIds` and `TrackedPortCount` are deleted; slot pruning is asserted through `GetSessionGeneration`. The remaining `PortSession.CanFire`/`PermittedTriggers`/`Fire` dead members are T-121 item 2 and stay open there. |
| T2-002, T2-003 | `7745919` | `PortSessionState` and `SessionLifecycleState` pin the integers EF Core already stores (zero-based). `PersistedPortStateMappingTests` asserts every member, so reordering one fails the build instead of reinterpreting a saved row. |
| T6-002 | `eae1289` | The four catch-alls over `PermissionKind` are gone: `Read`, `HasRationale`, `PromptAsync` and `IsRequiredOnThisPlatform` name every member and throw on an unknown one. `Read` and `HasRationale` now ask `PermissionKindMapping`, so the permission names and the all-or-any rule have one home. |
| C2-014 | `eae1289` | `ToAndroidPermission` names every `PermissionKind`, returns `null` for the battery settings intent (which has no runtime result), and throws for an unknown member instead of silently reporting background location. |
| C2-010 | `3da54c6` | `RequestPermissionsAndWaitAsync` is deleted and location plus background location join `PermissionRequestQueue`. `ActivityPromptHost.Show` is the only `RequestPermissions` call site, so the queue's `SemaphoreSlim` is the only serialization point for a prompt. |
| C2-011 | `3da54c6` | The static `MainActivity.OnPermissionResult` event and its invocation are deleted. A prompt is completed only through `PermissionRequestQueue.Complete(requestId, granted)`; the queue abandons its waiter when the activity goes away, so no process-global subscriber can settle a later request. `PermissionSeamTests` and `SingleFlightPromptHost` make overlap a failure. |
| C2-012 | `73c578a` | Both KISS connectors, the bonded-device provider and the LE scanner request `PermissionKind.Bluetooth` through `IPermissionService` and report the result to `IPermissionAttentionReporter`; `BluetoothAccessRequest` is the only boundary that translates the outcome into the connector's exception. `BluetoothPermissionDecision` and the helper's own check/prompt path had no production caller and were deleted in T-008. |
| C2-013 | `d734287` | The grant read has one reader: `AndroidPermissionService.Read` folds the table's names by the kind's satisfaction rule, and `LocationService` asks `IPermissionService.Read` instead of duplicating the fine-or-coarse check. `BluetoothPermissionHelper.HasBluetoothPermissions` and the four `MainActivity` pre-checks are gone; the rationale read lives only in `AndroidPermissionService.HasRationale`. |
| S8-002 | `d734287` | The fine-or-coarse location rule exists once, as `PermissionSatisfaction.Any` in `PermissionKindMapping`; `AndroidPermissionService.Read`, `LocationService` and the seam test all fold through `IsSatisfied` instead of spelling out the OR. |
| S8-003 | `d734287` | `PermissionGrantTracker` remains the only writer of the transition log. `MainActivity.RecheckPermissionGrants` feeds `PermissionResumeReport` and no longer logs the same transition a second time. |
| C2-018 | `cba1bce` | `PortType` is the one domain identity, `IPortTypeSettings.Type` reports it, and `PortRecordMapper` is the only file containing the port or transport discriminator strings. The dead `[JsonPolymorphic]`/`[JsonDerivedType]` attributes are deleted because port configuration is stored in SQLite, not the settings JSON. The editor selects a `PortType` for the three port sections. |
| C2-019 | `cba1bce` | The mapper's settings catch-all throws instead of writing `null`, `TryParsePortType` reports an unknown stored string through `ReportUnusable`, and `PortTypeDisplayName.ForType`/`DefaultNameTemplate` switch exhaustively instead of naming every unknown type "KISS". `PortTypeMappingTests` pins the values, the round trip, the display pair and the unknown-row report. |
| S1-001 | `cba1bce` | The discriminator literals live only in `PortRecordMapper`; the mapper tests call `ToStorageString` instead of restating them. An unknown value is parsed by `TryParsePortType`, which returns false rather than a sentinel type. |
| S8-005 | — | Still open. T-009 did not move `BluetoothDeviceAddress` into core or replace the raw `DeviceAddress` strings in `KissTransportSettings`/`PortRecord`; that remains a separate validation change despite the roadmap listing S8-005 under T-009. |
| A020–A030 | `684872c` | T-014 adds the eleven Phase 0 rules to `ArchitectureBoundaryScanner`; each has a synthetic-source test and each allow-list entry names the Phase 8 task that deletes it. This row closes no finding: it records where the gate lives and that `ArchitectureBaseline.Entries` is still empty. |
| T2-001, T6-001 | `cb58683` | `KissTransportKind` names explicit values (`Unknown = 0`, `Tcp = 1`, `BluetoothClassicSpp = 2`, `BluetoothLe = 3`), and `KissTransportKindResolver.FromSettings` throws `ArgumentOutOfRangeException` for a settings type it does not know instead of absorbing it as `Unknown`. Only a port with no transport configured resolves to `Unknown`. `KissTransportKindTests` pins the values, the three mappings, the null case and the throw. |
| T5-001 | `824d20f` | `AddEditPortViewModel` dispatches on `PortType` and `KissTransportKind`, never on `typeof` (`grep -c "typeof("` is zero). The six form sections are ViewModel projections (`IsAprsIs…`, `IsKiss…`, `IsAfsk…`, `IsTcp…`, `IsBluetoothLe…`, `IsBluetoothClassic…`), and an unsupported transport is an explicit `ArgumentOutOfRangeException` state instead of a crash raised from a form field. |
| S9-005 | `824d20f` | `TypeNameToIsVisibleConverter` and its two tests are deleted; the view binds kinds and the editor's section visibility is a projection. `KissTransportKindResolver` is now the kind-to-settings-type bridge (`FromSettingsType`, `SettingsType`) and `KissConnectionStatusText.TransportDisplayName(KissTransportKind)` replaces `PortTypeDisplayName.ForTransportType(Type)`. `EnumDisplayConverter.ConvertBack` returns `BindingOperations.DoNothing` instead of parsing localized text back into an identity. |
| S8-007 | `fd42195` | The four audio services read `SampleRate.CdAudio`, so `44100` exists only in `Models/Quantities/SampleRate.cs`; `EverySampleRateLiteral_HasOneHome` scans the production tree and fails if the literal appears anywhere else. |
| T3-001 (partial) | `fd42195` | `Hertz`, `BaudRate` and `SampleRate` are validated readonly record structs, and `AfskModulator`/`AfskDemodulator` take them as parameters instead of reading `const`s. Latitude, longitude, speed, course and port id remain open: positions travel as `Geo.Coordinate` through the map layer and the persisted packet rows, so they need their own task and ADR (ADR-0034 records the deferral). |
| T3-001 (remainder) | `75058b3` | `ModemMode` and `DetectorKind` are explicit-valued enums, and `ModemProfile` carries `BaudRate`, `Hertz` and `DetectorKind` instead of primitives; `ModemProfiles.For` is the only place the mode numbers live and throws for an unknown mode. Latitude, longitude, speed, course and port id stay deferred to their own task and ADR (ADR-0034). |
| M1-001 | `ece3e4d` | Closed. Measured 113 of 200 frames (56.5%) decoded at 6 dB SNR (baseline 38%, target 45–47%, ideal 51%, bound 62%). Result achieved with BandPassFilter.GuardFraction 0.3→0.17 change, landing within 0.5 dB of noncoherent bound. The earlier measurement identified two bottlenecks: the band-pass filter's equivalent noise bandwidth of 1906 Hz against a 1600 Hz pass band (~0.8 dB loss), and the two-bit correlator window costing ~1.3 dB versus a single-bit matched filter. The GuardFraction reduction addressed the first; the second remains a candidate for future work. Trigger complete: M2's per-port audio work may now proceed. |
| T-027 | `b4d9d5d` | M1 closed. The suite is 3606 green with 0 warnings, and the four T-023 criteria are measured: 99 % of frames at 10 dB SNR, 89 % at 8 dB, zero frames with a valid FCS from 10 000 noise bursts, and the carrier offset within 5.05 Hz RMS at 20 dB. The numbers are recorded in ADR-0002, ADR-0003, ADR-0004 and ADR-0005. No Phase 0 finding named M1 as a dependency, so no status changed; the seam tests those tasks installed (`PortSessionSeamTests`, `PermissionSeamTests`, `ModemStatisticsSeamTests`) stayed green through the milestone. `M1-001` stays open and its trigger has now been reached: it is the gate before M2's per-port audio work. |

### Phase 2 (M2) — audio, device and modem findings

Phase 2 renamed the AFSK settings type and added the per-port audio graph, so the ledger rows below are
the ones that name audio, an audio device or a modem. Rows are marked `Closed` with the commit that
landed the change, or `Deferred` with the reason it is still open.

| ID | Status | Commit | Note |
|---|---|---|---|
| S8-007 | Closed | `fd42195` | The four audio services already read `SampleRate.CdAudio`; `AndroidAudioCaptureSession`/`AndroidAudioPlaybackSession` now report the negotiated rate and `44100` still has one home in `Models/Quantities/SampleRate.cs`. |
| S10-004 | Closed | `046d70e` | `AudioStreamService` (whose stop path was `Task.Run` + `GetAwaiter().GetResult()`) is deleted. `AndroidAudioCaptureSession.ReadAsync` awaits the blocking read and `DisposeAsync` calls `AudioRecord.Stop()` synchronously; the capture loop is a task `AfskModem.StopAsync` awaits, so no caller blocks the thread pool. |
| C2-019 | Closed | `cba1bce` | Remainder closed before Phase 2; recorded here because the soundcard rename (T-034) is the last reader of the `"afsk"` discriminator and the mapper's exhaustive `PortType` switch. |
| T2-007 | Partial | `166a13c` | `ModemMode` (T-034/T-035), `PttMethod` and `AudioDeviceDirection` now declare explicit numeric values. `AudioRouteKind`, `AudioTransmitBlockReason` and `AudioTransmitState` still rely on declaration order; the cross-cutting enum audit remains deferred to Phase 8's typing slice (T-121). |
| S2-006 | Deferred | — | `PortSessionManager` grew with the device-lease acquisition, release and error paths, so it is further from the line budget, not closer. Its only scheduled shrink is T-102's lifecycle split; splitting it inside M2 would scatter the lease logic that the acceptance test just pinned. |
| S8-005 | Deferred | — | Still open. Phase 2 did not move `BluetoothDeviceAddress` into core or replace the raw `DeviceAddress` strings; that remains a separate validation change (unchanged from the T-009 note above). |

No `C2` finding names the per-port audio sessions, the lease registry, the DSP worker or the PTT keyer,
because those were written after the Phase A audit; their invariants are held by `PortAudioSeamTests`,
`AudioDeviceLeaseRegistryTests` and `DspWorkerSeamTests` rather than by a ledger row.
