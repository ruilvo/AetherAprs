<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Phase 8 — The remaining cleanup

[Back to the roadmap](../ROADMAP.md)

The findings the foundation phase did not need to close, ordered by dependency. Every task here closes
ledger rows in `docs/audits/deslop-ledger.md`. None of them changes user-visible behaviour except where
the task says so explicitly.

**Why this phase is last and not first.** A 1333-line file with two contradictory state machines does not
become correct when you cut it in half; it becomes two files that still disagree. The semantic fixes
(T-001–T-014) are a reshape, the splits (T-102–T-108) are a move. Move after reshape, never before.

**Ordering inside the phase.** Packet kind, then callsign identity, then delivery state — each depends on
the previous one's identity type. Settings and keep-alive are independent. The splits come after the
semantics. The UI and async work comes last because it touches files the splits move.

**Depends on.** Phase 0 complete. T-087 onward is also safe to run in parallel with M3–M7 provided no task
names a file another task is moving; check the *Files* lists.

---

## 8.1 Packet kind — one home for a closed set

#### T-087 — `PacketKind` is an enum, and the strings live in one mapper

| | |
|---|---|
| Size | M |
| Depends on | T-009 |
| Closes | C2-020, S1-002 |
| ADR | required: "Packet kind is an enum with explicit values" |

**Files.** new `AetherAprs/Models/Aprs/Packets/PacketKind.cs`,
`AetherAprs/Data/Mappers/PacketRecordMapper.cs`, `AetherAprs/Data/Entities/PacketRecord.cs`

**Why.** The packet kind has three homes: the 13-type `AprsPacket` hierarchy, a `PacketTypes` static class
of 12 string constants (`PacketRecordMapper.cs:20-34`), and the persisted `string PacketRecord.PacketType`
column (`PacketRecord.cs:61`, indexed, max length 16). Nothing links them.

**Do exactly this.**

1. `PacketKind` — enum with explicit values, one member per record type: `Unknown = 0`, `Position = 1`,
   `Message = 2`, `Object = 3`, `Status = 4`, `Weather = 5`, `Telemetry = 6`, `MicE = 7`, `ThirdParty = 8`,
   `Bulletin = 9`, `Query = 10`, `UserDefined = 11`. **The numbers are stored**; record that in the doc
   comment.
2. Delete `PacketTypes`. Its twelve strings become two methods on `PacketRecordMapper`:
   `ToStorageString(PacketKind)` and `TryParsePacketKind(string, out PacketKind)`, both exhaustive with a
   throwing `default`.
3. `AprsPacket` gains `abstract PacketKind Kind { get; }`, implemented as a constant per sealed record. The
   hierarchy stays — it carries different data per case, which is the other half of `S1`'s target.
4. `PacketRecord.PacketType` stays a `string` column. Changing the column type is a migration for no
   benefit; the mapper owning the string is the point.

**Write these tests first.** `AetherAprs.Tests/Data/Mappers/PacketKindMappingTests.cs`

- `EveryPacketKind_HasAnExplicitNumericValue` — all twelve asserted literally.
- `EveryPacketType_RoundTripsThroughItsRecord` — iterate `Enum.GetValues<PacketKind>()`, build a record,
  read it back, assert the kind.
- `EveryAprsPacketType_ReportsItsKind` — iterate the sealed records via a test factory list; assert each
  reports the kind its mapper arm writes. **This is the test that couples the two homes.**

**Do not.** Do not add a `default:` arm anywhere. A new packet type must fail to compile.

**Done when.** The three tests pass, `grep -rn "PacketTypes" AetherAprs` returns nothing, and the ADR is
written with the index row and `Decisions` bumped.

---

#### T-088 — A packet that cannot be read is a value, not a null

| | |
|---|---|
| Size | M |
| Depends on | T-087 |
| Closes | C2-021, S5-004, T2-005 |
| ADR | none |

**Files.** `AetherAprs/Data/Mappers/PacketRecordMapper.cs`

**Why.** `ResolvePacketType` ends `_ => PacketTypes.Unknown` (`:56`) and `MapToPacket` ends
`_ => new UnknownPacket` (`:372-380`); every arm is guarded by `when record.X is not null`, so a stored
`Status` row whose owned record is missing becomes `UnknownPacket` silently. `MapToPacket` also wraps
everything in `catch (Exception) { LogWarning; return null; }` (`:394-403`) — a nullable return that turns
a parse bug into a missing packet.

**Do exactly this.**

1. Replace the guarded arms: a row whose kind is `Status` but whose status row is missing resolves to a
   **new** `UnreadablePacket` record carrying the kind and the reason. That is a value the UI can show;
   `UnknownPacket` means "this build does not know this kind", which is a different fact.
2. `MapToPacket` returns `AprsPacket` (non-nullable). A failure to parse produces `UnreadablePacket` with
   the exception's message, logged once at `Warning` with the packet id.
3. `PositionFormat` (`Models/Aprs/PositionFormat.cs:10-28`) is stored both by name in settings and as an
   implicit int in `PacketRecord.cs:142`, and it selects the wire format. Give it explicit values and one
   storage home; the packet row keeps the int, the settings file keeps the name, and one mapper converts.

**Write these tests first.** Append to `PacketKindMappingTests`

- `AKindWhoseOwnedRowIsMissing_BecomesUnreadableNotUnknown`.
- `AParseFailure_IsAnUnreadablePacketNotANullRow` — the return type makes this a compile-time fact; assert
  the record carries the reason.
- `EveryPositionFormat_HasAnExplicitNumericValue`.
- `EveryPositionFormat_SelectsExactlyOneWireFormat` — a `[Theory]` over the members.

**Done when.** Four tests pass; `MapToPacket` has no nullable return.

---

#### T-089 — The packet detail view reads the kind, not the string

| | |
|---|---|
| Size | S |
| Depends on | T-087 |
| Closes | S1-003 |

**Files.** `AetherAprs/ViewModels/Pages/PacketDetailsViewModel.cs`

**Do exactly this.** Replace the string switch at `:309-324` (`"Position"` / `"Message"` / `"Object"`) with
an exhaustive switch over `PacketKind`. Add the `Unreadable` case from T-088. A missing case must not
compile.

**Write these tests first.** `AetherAprs.Tests/ViewModels/Pages/PacketDetailsViewModelTests.cs`

- `EveryPacketKind_ProducesDetailRows` — iterate the enum; no case throws, no case is empty.
- `AnUnreadablePacket_ExplainsWhyRatherThanShowingNothing`.

**Done when.** Both pass; `grep -n '"Position"' AetherAprs/ViewModels` returns nothing.

---

## 8.2 Callsign identity — one comparer, one policy

#### T-090 — One identity type and one comparer

| | |
|---|---|
| Size | M |
| Depends on | — |
| Closes | C2-022, T3-003 |
| ADR | required: "Callsign identity and the SSID policy" |

**Files.** `AetherAprs/Models/Aprs/Callsign.cs`, `AetherAprs/Models/Aprs/AprsAddress.cs`,
new `AetherAprs/Models/Aprs/AprsAddressComparer.cs`

**Why.** Six comparison mechanisms disagree. `MessageService.cs:563` normalises to upper invariant;
`:567-568,577,585` compare `Base` with `StringComparison.Ordinal` **ignoring SSID**; `:683` uses
`cached.Peer.Equals(peer)` (record struct, so Base+SSID); `MessageTemplateService.cs:152` uses
`destination.Base == peer.Base`; `ReceivedBeaconsMapLayerService.cs:99,650-653` uses a
`HashSet<string>` with `OrdinalIgnoreCase` on strings. So two copies of one message from `N0CALL-1` and
`N0CALL-2` are not deduplicated, while an ACK from `N0CALL-2` for a message addressed to `N0CALL-1` is
rejected.

**Do exactly this.**

1. `AprsAddressComparer` — a single `sealed class` implementing `IEqualityComparer<AprsAddress>`, with two
   named static instances because the two rules are genuinely different and both are needed:
   `Station` (Base only, case-insensitive — "is this station part of my station?") and
   `Address` (Base + SSID, case-insensitive — "is this the exact endpoint?").
2. The names say which question each answers. A caller that wants the other one has to say so, which is
   the whole fix: the ambiguity becomes a choice.
3. `Callsign.TryParse` becomes the only parser. Delete the hand-written second parser at
   `AprsIsModem.cs:706-726` (`LastIndexOf` vs `IndexOf`, `int.TryParse` accepting sign and whitespace).
4. Document in `AprsAddress`'s XML comment that `Text` collapses SSID 0 with "no SSID" while record
   equality keeps `SsidText`, and state that the comparer, not `Text`, is the identity.

**Write these tests first.** `AetherAprs.Tests/Models/Aprs/AprsAddressComparerTests.cs`

- `StationComparer_IgnoresSsid` — `N0CALL-1` equals `N0CALL-2`.
- `AddressComparer_SeparatesSsid` — the same two are different.
- `Both_IgnoreCaseAndSurroundingWhitespace`.
- `Both_DistinguishDifferentBases` — the assertion that stops someone "simplifying" to a base-only world.
- `TheModemParser_AcceptsExactlyWhatCallsignTryParseAccepts` — a `[Theory]` over 20 valid and 20 invalid
  inputs, run through both. Once the duplicate parser is gone this test is the record of why.

**Done when.** Five tests pass and `grep -rn "LastIndexOf('-')" AetherAprs/Modems` returns nothing.

---

#### T-091 — Dedup and ACK matching use the chosen comparers

| | |
|---|---|
| Size | M |
| Depends on | T-090 |
| Closes | C2-022 (remainder) |

**Files.** `AetherAprs/Services/Messaging/MessageService.cs`,
`AetherAprs/Services/Messaging/MessageTemplateService.cs`,
`AetherAprs/Services/UI/ReceivedBeaconsMapLayerService.cs`

**Do exactly this.**

1. Inbound dedup keys on `AprsAddressComparer.Address` — the full address — so `N0CALL-1` and `N0CALL-2`
   delivering the same message number are two distinct messages. Replace the string key
   `$"{source}|{messageNumber}"` (`:1167`) with a record key carrying an `AprsAddress` and the message
   number.
2. "Is this for me?" uses `AprsAddressComparer.Station` — the SSID is not part of "my station".
3. ACK matching uses `Address` — an ACK from a different SSID is not an ACK for that message.
4. `MessageTemplateService.cs:152` and the map layer's `HashSet<string>` become comparer uses too.

**Write these tests first.** Append to `AetherAprs.Tests/Seams/CallsignIdentitySeamTests.cs`

- `TwoSsidsOfOneStation_AreNotDeduplicatedAgainstEachOther`.
- `AnAckFromADifferentSsid_DoesNotCloseTheMessage` — the bug this task fixes, as a test.
- `AnAckFromTheSameAddress_ClosesTheMessage`.
- `AStationMatch_IgnoresSsid` — "for me" still works when the operator has an SSID.

**Done when.** Four tests pass, and each one fails on `HEAD` before the change.

---

#### T-092 — Query results are not a dictionary keyed by a computed string

| | |
|---|---|
| Size | M |
| Depends on | T-090 |
| Closes | S4-001 |

**Files.** `AetherAprs/Data/Packets/IPacketQueryService.cs`,
`AetherAprs/Data/Packets/PacketQueryService.cs`

**Why.** `IPacketQueryService.cs:40,49` returns `Task<IReadOnlyDictionary<string, PacketRecord>>` keyed by
computed `Source.Text`. `AGENTS.md` forbids it explicitly. `ByCallsign` (`:443-444`) uses `ToDictionary`,
which **throws** on duplicate keys — and duplicate keys are possible, because `Source.Text` collapses
SSID.

**Do exactly this.**

1. Replace the dictionary with `IReadOnlyList<PacketRecord>`. The view groups and orders; the query returns
   a list.
2. If a caller genuinely needs a lookup, it builds one from the list where it owns the key, with the
   comparer from T-090.
3. Delete the `ToDictionary` call.

**Write these tests first.** `AetherAprs.Tests/Data/Packets/PacketQueryServiceTests.cs`

- `TwoSsidsOfOneStation_BothAppear` — the case that throws today.
- `AnEmptyResult_IsAnEmptyListNotANull`.

**Done when.** Both pass; `grep -n "Dictionary<string" AetherAprs/Data/Packets` returns nothing.

---

## 8.3 Delivery state — one predicate

#### T-093 — One `IsOpen`, translated once

| | |
|---|---|
| Size | L |
| Depends on | T-091 |
| Closes | C2-023, C2-025, C2-026, S4-002 |
| ADR | required: "Delivery state transitions have one owner" |

**Files.** `AetherAprs/Data/Messaging/OutboxMessageStore.cs`, `AetherAprs/Services/Messaging/MessageService.cs`,
`AetherAprs/Models/Messaging/MessageDelivery.cs`, `AetherAprs/Models/Messaging/StoredMessage.cs`

**Why.** "May this message still change?" has three answers: `MessageDelivery.IsOpen => Queued or Pending`
(`MessageDelivery.cs:72-73`), four hand-written SQL copies (`OutboxMessageStore.cs:227,281,351,388`), and
`StoredMessage.IsCancelable` (`:80-84`) which includes transient `Sending` and requires a `LogicalId`. The
UI can therefore offer a cancel the store refuses. Delivery legality is also re-derived on both sides, and
`MessageService.cs:987-989` uses the **throwing** `MessageDelivery.Fire` inside a lock, contained only by
`catch` at `:1000`. Expiry has two independent drivers (`:916-920` and `DatabaseMaintenanceWorker.cs:175-176`).

**Do exactly this.**

1. `MessageDelivery.IsOpen` is the **only** predicate. Every SQL predicate is generated from a single list
   of open states declared beside the enum, so adding a state changes one place and the query follows.
2. `StoredMessage.IsCancelable` becomes the same predicate plus one explicit condition that is genuinely
   view-specific (the logical id requirement), named so a reader sees it is an addition.
3. The store is the only place a transition happens. `MessageService` asks "can this transition?" and
   obeys the answer; it does not call `Fire` and catch.
4. Expiry has one driver. Pick the maintenance sweep (it already runs on a timer and already owns
   `ExpireAsync`) and delete `ExpireOutboxAsync` from the retry tick. One notion of "as of".
5. `MessageService.threadsByPeer` (`:1244`, parameter `:1381`) keyed by `peer.ToString()` becomes keyed by
   `AprsAddress` with the comparer from T-090. `MessageTemplate.FieldDefaults` and the document's mutable
   dictionary become a record, and the values dictionary that crosses a method boundary (`:164`, `:206`)
   becomes a parameter list or a record.

**Write these tests first.** `AetherAprs.Tests/Seams/MessageDeliverySeamTests.cs`

- `EveryIsOpenState_IsAcceptedByTheStoreAndTheViewModel` — a `[Theory]` over `MessageDelivery` members; for
  each, ask the store's predicate and `StoredMessage.IsCancelable` and assert they agree except where the
  named view rule applies. **This is the agreement assertion.**
- `AnIllegalTransition_IsRefusedNotThrown` — the service path returns a refusal.
- `Expiry_HappensOnceRegardlessOfHowManyTicksFire`.
- `AThreadKey_UsesTheStationComparer` — two SSIDs of one station group together.

**Done when.** Four tests pass, `grep -c "Queued.*Pending" AetherAprs/Data/Messaging` is one, and the ADR
is written.

---

#### T-094 — One attempt count

| | |
|---|---|
| Size | S |
| Depends on | T-093 |
| Closes | C2-024 |

**Files.** `AetherAprs/Data/Messaging/OutboxMessageStore.cs`,
`AetherAprs/Services/Messaging/MessageService.cs`, `AetherAprs/Models/Messaging/StoredMessage.cs`

**Why.** One integer, four encodings: `record.AttemptCount++` (`OutboxMessageStore.cs:102`),
`RetryCount = max(0, durable.AttemptCount - 1)` twice (`MessageService.cs:1292,1335`), live
`RetryCount++` (`:854`), and display `RetryCount + 1, MaxRetries + 1` (`StoredMessage.cs:114-117`).

**Do exactly this.**

1. `AttemptCount` (attempts made, 1-based after the first) is the persisted fact and the only stored value.
2. `RetryCount` is a **computed** property: `AttemptCount - 1`, clamped at zero. Not a field.
3. The display reads the same computed pair. No `+ 1` anywhere outside the one property.

**Write these tests first.** Append to `MessageDeliverySeamTests`

- `AfterOneAttempt_AttemptCountIsOneAndRetryCountIsZero`.
- `AfterThreeAttempts_RetryCountIsTwo`.
- `NoCallSite_AddsOneToACount` — a source-text test over `Messaging/` for `+ 1` adjacent to a count
  identifier. If it is too blunt, replace it with three assertions on the computed property.

**Done when.** The tests pass and `RetryCount` has no setter.

---

#### T-095 — Delete the messaging code nothing reaches

| | |
|---|---|
| Size | M |
| Depends on | T-093 |
| Closes | S7-001, S7-002, C2-027, S7-003 |

**Files.** `AetherAprs/Services/Messaging/MessageService.cs`,
`AetherAprs/Services/Messaging/IMessageTemplateService.cs`,
`AetherAprs/Services/Messaging/MessageTemplateService.cs`,
`AetherAprs/ViewModels/Dialogs/MessageTemplateDialogViewModel.cs`

**Why.** `MessageService.InitializeAsync` has **no production call site** — `StartupStepFactory` declares
ten steps and none touches `IMessageService`, and there is zero
`GetRequiredService<IMessageService>` — so `LoadMessagesAsync` (`:1204-1378`) never runs in the shipped
app. `IMessageCommands.MessageCommitted` has no production subscriber. Template expansion is implemented
twice, and the *tested* copy (`MessageTemplateService.Apply`) is the dead one, while
`MessageTemplateDialogViewModel.ApplyTemplate` (`:206-217`) ships with a different dictionary comparison.

**Do exactly this.**

1. **Verify the claim yourself before deleting.** Run the greps in this task's *Why*, confirm zero
   production callers, and record the grep output in the commit body. If a caller exists, stop and report —
   the ledger is wrong and the task needs rewriting.
2. Delete `InitializeAsync` and `LoadMessagesAsync`. If a startup step is genuinely needed later, it is
   declared in `StartupStepFactory` (`A010`) and lands with a caller.
3. Delete `MessageCommitted` and its fan-out (`:429-448`).
4. One template expander, and it is the shipped one: move
   `MessageTemplateDialogViewModel.ApplyTemplate`'s algorithm into `MessageTemplateService.Apply`, make the
   view model call it, and delete the view model's copy. The dictionary comparison becomes
   `OrdinalIgnoreCase` in one place.
5. The magic `67` (max message bytes) currently exists as three named constants
   (`MessageService.cs:34`, `MessageTemplateService.cs:30`, `BulletinService.cs:39`) and twice as prose
   (`MessageService.cs:234`, `BulletinService.cs:68`). One constant on the type that owns the protocol
   limit; the other two reference it.

**Write these tests first.** Append to `MessageDeliverySeamTests`

- `TheShippedTemplateExpander_IsTheTestedOne` — a source-text assertion that exactly one type implements the
  algorithm, plus a behavioural test of that type.
- `TheMessageByteLimit_HasOneDeclaration`.

**Do not.** Do not keep `InitializeAsync` "because a UI might call it later". Design stance 10.

**Done when.** Both tests pass, the deleted line count is in the commit body, and the suite is green.

---

#### T-096 — One retry policy per concern, and a named owner for each

| | |
|---|---|
| Size | M |
| Depends on | T-094 |
| Closes | C2-028, T3-002 |

**Files.** new `AetherAprs/Services/Resilience/ExponentialBackoff.cs`,
`AetherAprs/Services/Ports/SessionCoordinator.cs`, `AetherAprs/Services/Messaging/MessageService.cs`,
`AetherAprs/Services/Beaconing/BeaconService.cs`

**Why.** Three retry schemes: `SessionCoordinator` jittered exponential 1 s→5 min
(`:1009-1018,183-184`); `MessageService.GetBackoff` un-jittered exponential with a settings-provided base
(`:507-511`); `BeaconService` flat 30 s (`:230`). One is jittered, two are not, and none can be tuned
together.

**Do exactly this.**

1. `ExponentialBackoff` — `sealed record` with `TimeSpan Base`, `TimeSpan Cap`, `bool Jitter`,
   `TimeSpan For(int attempt)` and equality so a test can assert the policy, not a delay value.
2. Three policy **instances** live with the three owners, constructed from their existing settings. The
   formula has one home; the parameters stay where they belong.
3. Jitter becomes an explicit parameter. If the message path should not jitter, the policy says so, and a
   reader can see the difference instead of inferring it from two copies of `Math.Pow`.

**Write these tests first.** `AetherAprs.Tests/Services/Resilience/ExponentialBackoffTests.cs`

- `WithoutJitter_IsExact` — attempt 1..5 asserted literally.
- `NeverExceedsTheCap`.
- `WithJitter_StaysWithinThePolicyBounds` — a seeded range assertion, not a wall-clock wait.
- `AttemptZeroAndBelow_IsTreatedAsTheFirstAttempt`.

**Done when.** Four tests pass; `Math.Pow` appears only in `ExponentialBackoff`.

---

#### T-097 — One write path to the database file

| | |
|---|---|
| Size | L |
| Depends on | — |
| Closes | C2-033, S2-010 |
| ADR | required: "One serialized write path" |

**Files.** `AetherAprs/Data/SqliteRuntimeWriter.cs`,
`AetherAprs/Data/Messaging/SessionStateWriter.cs`,
`AetherAprs/Data/AppSavedDataInitializer.cs`, `AetherAprs/Data/AppDbContext.cs`

**Why.** Three serialization stories for one file. `SqliteRuntimeWriter` has a bounded channel (`:72-76`)
**and** a second independent `lock (_gate)` (`:106,148,188`), with `SingleWriter` left false.
`SessionStateWriter` has its own bounded channel (`:47-52`, capacity 1, `DropOldest`) with its own
coalescing loop and its own swallow-and-log. `AppSavedDataInitializer` writes outside both
(`db.Database.Migrate()` `:105`, `db.SaveChanges()` `:192`) while `SqliteRuntimeWriter.cs:21` claims it
serializes typed persistence. So the documented invariant is not the enforced one.

**Do exactly this.**

1. One writer, one channel, `SingleWriter = true`. The `lock (_gate)` goes: it is redundant with a
   single-writer channel and it is the reason the `SingleWriter` flag was never safe to set.
2. `SessionStateWriter` becomes a **sender** to that channel (coalescing stays where it is, in the sender,
   because capacity 1 with `DropOldest` is the right shape for state), not a second writer.
3. `AppSavedDataInitializer`'s writes become commands through the same channel. Migration at startup is the
   one exception and it is declared: it runs before any port exists, so it cannot overlap. Write that
   reason in the file, because it is the exception that will be questioned.
4. The class comment on `SqliteRuntimeWriter` is corrected to state what is actually true.

**Write these tests first.** `AetherAprs.Tests/Seams/DatabaseWriterSeamTests.cs`

- `NoSecondWriterExists` — a source-text test: only one `Channel.CreateBounded` under `Data/` with
  `SingleWriter = true` set.
- `AStateWriteAndAPacketWrite_NeverInterleave` — the ordering assertion, using a recording command.
- `StoppingTheWriter_DrainsEveryQueuedCommand` — the pattern `SqliteRuntimeWriter` already gets right.

**Do not.** Do not introduce a second writer "temporarily". That is the state being fixed.

**Done when.** Three tests pass, `SingleWriter` is true, and the ADR is written.

---

## 8.4 Settings — two graphs become one

#### T-098 — One settings write path, one file discovery, one culture

| | |
|---|---|
| Size | M |
| Depends on | T-097 |
| Closes | S8-008, S8-009, C2-033 (remainder) |
| ADR | none |

**Files.** `AetherAprs/Services/Configuration/ConfigurationService.cs`,
`AetherAprs.Android/Application.cs`, `AetherAprs/Factories/ServiceProviderFactory.cs`,
`AetherAprs/App.axaml.cs`, `AetherAprs.Android/MainActivity.cs`

**Why.** Three duplications that all live on the settings *file* path rather than in the settings graph:

- `PersistMigratedSettings` (`ConfigurationService.cs:277-307`) re-implements `SaveJsonAsync`
  (`:634-654`) synchronously. Two writers for one file; the synchronous one exists because it runs during
  load, which is a reason to order the calls, not a reason to keep two implementations.
- The settings directory is resolved at `:98` and again at `:569`. Two answers to "where is the file".
- `appsettings.json` and `appsettings.Development.json` are known at two sites with two independent
  `#if DEBUG` decisions (`Application.cs:78-81,114-117` versus `ServiceProviderFactory.cs:117-120`), so a
  Debug build can load one set and describe another.
- The UI culture is applied three times (`Application.cs:94`, `MainActivity.cs:214`, `App.axaml.cs:167`)
  with `new AndroidUiCultureProvider()` constructed at both Android sites. Three applications of one
  setting; the order decides the winner.

**Do exactly this.**

1. `PersistMigratedSettings` calls `SaveJsonAsync`. It does not have its own serializer, its own path
   resolution or its own write.
2. One directory resolution, used by both the load and the save path.
3. One `SettingsFiles` type owns the two file names and the one `#if DEBUG` decision. Both consumers ask it.
   The `#if` may only appear in that type.
4. One culture application, in `App.axaml.cs` where the Avalonia lifetime starts. Delete the other two,
   and delete the duplicate provider construction. The provider itself is injected.

**Write these tests first.** Append to `SettingsShapeSeamTests`

- `TheLoadedFileAndTheSavedFile_AreTheSameFile` — the bug this task closes, as one assertion.
- `OneCultureApplicationExists` — a source-text test: `AndroidUiCultureProvider` is constructed in exactly
  one place.
- `TheDebugFileSet_IsDecidedInOnePlace` — a source-text test: the `appsettings.Development.json` literal
  appears once.

**Do not.** Do not move the file-name decision into the composition root "because it is startup". The
composition root registers; it does not own a filename.

**Done when.** Three tests pass and `ConfigurationService` has one save implementation.

---

#### T-099 — One settings graph

| | |
|---|---|
| Size | L |
| Depends on | T-097 |
| Closes | C2-029, C2-030, S4-004 |
| ADR | required: "One settings document, no mirror graph" |

**Files.** `AetherAprs/Configuration/Settings/Documents/*`,
`AetherAprs/Configuration/AprsSettings.cs`, `AetherAprs/Configuration/Settings/AppSettings.cs`,
`AetherAprs/Services/Configuration/ConfigurationService.cs`,
`AetherAprs/Services/Configuration/LegacySymbolKeyNormalizer.cs`,
`AetherAprs/ViewModels/Pages/SettingsViewModel.cs`

**Why.** `AppSettingsDocument` mirrors `AppSettings` 1:1, `AprsSettingsDocument` mirrors `AprsSettings`
26 properties to 26, `MapSettingsDocument` 2 to 2, and `SettingsViewModel`'s constructor
(`:212-243`) is a third 27-line hand-maintained copy. Drift has already happened:
`[JsonPropertyName("SymbolTableCharacter")]` exists on **both** graphs (`AprsSettings.cs:61,71,82` and
`AprsSettingsDocument.cs:37,44,51`) but cannot take effect, because binding goes through
`IConfiguration.Bind`, which matches CLR names — so the save path writes `Aprs:SymbolTableCharacter`, the
load path binds `Aprs:SymbolTable`, and `LegacySymbolKeyNormalizer` repairs it on **every load, forever**.

**Do exactly this.**

1. The document graph becomes the only shape. `AppSettings` is built **from** it, in one mapping method,
   with no per-property hand copy where a mechanical mapping can do it. Where a property genuinely differs,
   the mapping says so and a test covers that property.
2. The unreachable `[JsonPropertyName]` attributes are the interesting case. Decide once, per property:
   either the JSON name is the CLR name (delete the attribute) or the binder must be replaced by a
   `System.Text.Json` deserialisation of the document (then the attribute is live). **Do not leave an
   attribute that advertises behaviour the code does not have** — that is the finding.
3. `LegacySymbolKeyNormalizer`'s one-time repair stays **only** if a settings file with the old key can
   actually exist on a real device. If it can, it runs once per schema version, not once per load. If it
   cannot, it is deleted.
4. `SettingsViewModel`'s constructor becomes `new AprsSettings(document.Aprs)` — one mapping, not 27 lines.

**Write these tests first.** `AetherAprs.Tests/Seams/SettingsShapeSeamTests.cs`

- `EveryPropertyOnTheSnapshot_HasASourceOnTheDocument` — reflection over both graphs; the missing-property
  assertion that would have caught the symbol drift.
- `SavingThenLoading_IsIdentity` — round trip every non-default value once.
- `TheLegacyKey_IsRepairedAtMostOnce` — or the normalizer is gone, and this test asserts that instead.
- `NoJsonPropertyNameAttribute_DisagreesWithTheBinder` — the structural test for the specific bug.

**Do not.** Do not add a `SettingsSchema.CurrentVersion` bump unless a persisted property is renamed or
retyped. If it is, the bump **and** an `ISettingsMigration` are mandatory, and the migration test is
written first.

**Done when.** Four tests pass and the ADR is written.

---

#### T-100 — Validation lives with the concept it validates

| | |
|---|---|
| Size | L |
| Depends on | T-009, T-099 |
| Closes | C2-031, S2-008, S3-002, S3-004 |
| ADR | none |

**Files.** `AetherAprs/Configuration/PortConfig.cs`, `AetherAprs/Configuration/KissTransportSettings.cs`,
`AetherAprs/Configuration/Settings/SettingsValidation.cs`,
`AetherAprs/Configuration/BeaconConfig.cs`, `AetherAprs/Configuration/Settings/BeaconConfigValidation.cs`,
`AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs`,
`AetherAprs/ViewModels/Pages/DynamicBeaconingViewModel.cs`

**Why.** Port rules exist **twice**: in throwing property setters (`PortConfig.cs:126-131,141-148,159-166,
242-248,259-265,277-284,296-303,314-321`; `KissTransportSettings.cs:41-49,57-65`) and in
`AddEditPortViewModel.TryValidate*` (`:685-844`). Nine of seventeen rules are duplicated and **eight exist
only in the ViewModel**, so any second writer of `PortConfig` bypasses them. One duplicated rule has a dead
branch: `:812-816` rejects a blank `TcpHost` while `:918` substitutes `DefaultHost`, so the rejection is
unreachable through `SaveAsync`. `SettingsValidation` is one god validator (16 constants, 20 methods, eight
unrelated concepts, plus `System.IO`) and the beacon comment limit `43` is declared twice.

**Do exactly this.**

1. **Parse, don't validate** (`T8`). Each port concept gets a `TryCreate` that returns a validated value:
   `SoundcardSettings.TryCreate`, `KissSettings.TryCreate`, the transport settings likewise. The setter
   stops throwing and the value is proved once.
2. The ViewModel keeps only the rules that are genuinely about **form state** (a field that is empty but
   will be filled, a selection not yet made). Any rule about a `PortConfig` moves to the type. After this
   task, a rule may not exist in both places — and the dead blank-host branch disappears rather than being
   ported.
3. `SettingsValidation` splits by concept. There is no free-floating validator left: callsign and SSID rules
   go to `Callsign`, symbol encoding to `Symbol`/`SymbolCode`, packet retention to the packet settings
   type, RF path grammar to the path type, tile source to the tile settings type, operator file-system
   paths stay at the IO edge with a comment saying why.
4. `BeaconConfig` gets `Validate` as the single entry point returning a result; `EnsureValid` and the 19
   static helpers go. `DynamicBeaconingViewModel`'s rule strings (`:465-553`) are **rendered from the
   result**, not restated. The `43` literal has one home.

**Write these tests first.** `AetherAprs.Tests/Configuration/PortValidationTests.cs`

- `EveryRule_HasExactlyOneHome` — a source-text test that a RuleId appears once. If that is too blunt,
  characterise it instead: for each of the 17 rules, a test that creates an invalid value through the
  **service** path (not the ViewModel) and asserts rejection. Any rule that survives only in the ViewModel
  fails here. **This is the test that proves the duplicate is gone.**
- `ABlankTcpHost_IsRejectedAtTheTypeNotSilentlyDefaulted`.
- `TheBeaconCommentLimit_HasOneDeclaration`.

**Done when.** All three pass; every one of the 17 rules is reachable without a ViewModel.

---

## 8.5 Keep-alive — one state owner

#### T-101 — One owner for "is the service running"

| | |
|---|---|
| Size | M |
| Depends on | T-073 |
| Closes | C2-015, C2-016, S8-004, S8-006 |

**Files.** `AetherAprs/Services/Platform/KeepAliveService.cs`,
`AetherAprs.Android/Services/Platform/AndroidForegroundService.cs`,
`AetherAprs/Services/Platform/IForegroundService.cs`

**Why.** Three owners: the core state machine (`KeepAliveService.cs:37-38,266-286`), the Android service's
own string-broadcast state (`AndroidForegroundService.cs:59-63,451-457`), and an adapter mirror that
recomputes `_isRunning`/`_startRequested` (`:502-504,644-666`). One transition is telemetered two or three
times (`:555`+`:84`, `:292`+`:659`, `:100`+`:640`+`:664`), so telemetry cannot be used to count transitions.
`ForegroundServiceType.None means ConnectedDevice` is implemented twice (`:519-521`, `:411-413`) against the
contract in `IForegroundService.cs:18-23`, and `SupportedTypes` is hardcoded (`:72-73`) while core derives
the same bitmask (`KeepAliveService.cs:288-303`). The battery exemption is also read outside the permission
adapter at `AndroidForegroundService.cs:157-178`.

**Do exactly this.**

1. Core owns the state. The Android service reports **transitions** (started, stopped, failed) and holds no
   state of its own beyond what it needs to answer the platform.
2. One telemetry event per transition. Delete the duplicates; if two sites both fire "started", one of them
   is not a transition.
3. `None means ConnectedDevice` becomes one function used twice.
4. `SupportedTypes` is derived from the reasons in use, exactly as core already does.
5. The battery-exemption read moves to the permission gateway (`IPermissionService.Read(PermissionKind.BatteryOptimization)`),
   which already implements it at `AndroidPermissionService.cs:132-142`. One reader.

**Write these tests first.** `AetherAprs.Tests/Seams/KeepAliveSeamTests.cs`

- `EveryTransition_IsTelemeteredExactlyOnce` — a `RecordingDiagnosticSink` with a count per event name.
- `TheReportedServiceType_MatchesTheReasonsInUse` — the hardcoded-mask bug as a test.
- `TheBatteryExemption_IsReadThroughThePermissionService` — a source-text or substitute assertion.

**Done when.** Three pass, and the transition counter in the diagnostics export is trustworthy.

---

## 8.6 Splits — one reason to change per file

Each of these is a **move** task. The behaviour is already correct by this point. If a split uncovers a
behavioural bug, stop, record a ledger row, and do not fold the fix into the move.

#### T-102 — Split `SessionCoordinator`

| | |
|---|---|
| Size | L |
| Depends on | T-004 |
| Closes | S2-001 |

`AetherAprs/Services/Ports/SessionCoordinator.cs` is 1333 lines with 12 reasons to change and **seven
top-level types in one file** (two enums, two records, one `EventArgs`, three interfaces). Split by
responsibility, not by line count: the supervision loop, the state persistence, the telemetry projection,
and the retry policy (`ExponentialBackoff` from T-096) each get an owner. Move each type into its own file
with its name; the namespace stays the folder path. `A024`'s allowance for this file is deleted when done.

**Proof.** `SessionCoordinatorTests` runs unchanged, and `PortSessionSeamTests` passes with no edit. The
seam test is the evidence the split did not change behaviour.

---

#### T-103 — Split `MessageService`

| | |
|---|---|
| Size | L |
| Depends on | T-093, T-095, T-096 |
| Closes | S2-002 |

`AetherAprs/Services/Messaging/MessageService.cs` is 1407 lines with 11 reasons: outbox, templates, retry,
formatting, history load (deleted in T-095), ACK matching, thread projection. Split by responsibility.
`A024`'s allowance for this file is deleted when done.

**Proof.** The seam tests from T-091 and T-093 pass unchanged.

---

#### T-104 — Split `AprsInfoFieldParser`

| | |
|---|---|
| Size | L |
| Depends on | — |
| Closes | S2-003, S3-001 |

`AetherAprs/Modems/Aprs/AprsInfoFieldParser.cs` is 1335 lines with 23 private statics over 13 field
grammars, mirrored by `AprsInfoFieldSerializer.cs` (18 statics). One type per field family: a grammar type
that parses and a serializer beside it, so a field's two directions are one file pair. The
`A024` allowance for both files is deleted when done.

**Proof.** The existing parser/serializer tests run unchanged; add a round-trip test per field family.

---

#### T-105 — Split `AddEditPortViewModel`

| | |
|---|---|
| Size | L |
| Depends on | T-011, T-100 |
| Closes | S2-004 |

`AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs` is 971 lines, of which 416 were type dispatch deleted
in T-011. What remains is: form state, three per-type form editors, BLE scanning with its own CTS
(`:40,421-484,486-495`), Classic enumeration (`:497-525`), connection progress (`:307-350`) and auto-naming
(`:296-300,527-540`). Split into the port form plus one editor per port type, with scanning behind a
service.

**Proof.** `AddEditPortViewModelSectionTests` from T-011 passes unchanged; add a save-round-trip test per
port type.

---

#### T-106 — Split `ReceivedBeaconsMapLayerService`

| | |
|---|---|
| Size | L |
| Depends on | — |
| Closes | S2-005, S2-012, S1-004, S8-010 |

857 lines, eight reasons: layer construction, subscription lifecycle, rebuild concurrency, querying, own-
station resolution, packet decoding, trail geometry (haversine + mercator), clustering/rendering, symbol
cache, selection, viewport policy. Also: the injected `IPortService` (`:86`) is **never read** after `:124`
— delete it; the string-keyed feature bags (`:637,705,706,754,759`) become a record; the 5 %
resolution threshold declared here (`:79-84`) and again in `IUserLocationLayerService.cs:64` gets one home.

**Proof.** The map layer's existing tests pass; add a marker-count test per packet kind.

---

#### T-107 — Split `ConfigurationService`

| | |
|---|---|
| Size | L |
| Depends on | T-099, T-097 |
| Closes | S2-007, S4-004, S5-005 |

704 lines, eleven reasons: load, save, migrate, bind, path resolution, legacy repair. Also
`PersistMigratedSettings` (`:277-307`) re-implements `SaveJsonAsync` (`:634-654`) synchronously, the
directory resolution is duplicated (`:98`, `:569`), `BindSection` swallows a whole section on any bind
exception (`:236-241`), and per-key logging records the **raw value** (`:260-266`) — which the privacy rule
forbids.

**Proof.** `SettingsShapeSeamTests` from T-099 passes unchanged; add a test that a bad key does not discard
its section and that no log line contains a raw setting value.

---

#### T-108 — Split the Android head

| | |
|---|---|
| Size | L |
| Depends on | T-101 |
| Closes | S2-011, S1-007 |

`MainActivity.cs` is 772 lines with 13 reasons; `AndroidForegroundService.cs` is 700 lines with **two types
in one file** (`:42-488` and `:493-699`); `BluetoothLeGattDuplexStream.cs` is 844. Move the second type into
its own file, move permission host behaviour into the gateway's host type, and move service-policy
behaviour out of the activity. `"STOP_FOREGROUND"` is declared twice in one file (`:48`, `:495`) and
`"MainDialogHost"` twice in `MainActivity.cs:559,561` while core owns the constant
(`DialogHostConfirmationService.cs:23`) — fix all three.

**Proof.** `UiThreadAffinityTests`, `DialogKeyboardTests` and the Android architecture rules A014–A019 pass
unchanged.

---

## 8.7 UI — one component per concept

#### T-109 — One scroll surface

| | |
|---|---|
| Size | M |
| Depends on | T-014 (rule `A029`) |
| Closes | S9-001 |

`ScrollablePageContent.axaml` (34 lines) is the **only** place `ScrollToFocusedControlBehavior` is attached
(ControlTemplate `:18-25`), and only `SettingsPage.axaml` uses it. Every other page hand-rolls
`<ScrollViewer Classes="PageContent">`: BulletinsPage:36, DynamicBeaconingPage:33, MessagesPage:29,
MessageTemplatesPage:35, ObjectsPage:35, PortsPage:31, SupportPage:26, AddEditPortPage. So the keyboard
covers the focused field on every form page except Settings.

Convert every page to `ScrollablePageContent`. Delete the raw `ScrollViewer` wrappers. Rule `A029` then
keeps it that way.

**Proof.** One headless layout test per form page: focus the last field, assert the content scrolls it into
the viewport (the headless host from commit `9035727` supports this).

---

#### T-110 — One list-state surface

| | |
|---|---|
| Size | M |
| Depends on | T-109 |
| Closes | S9-002 |

Every list page hand-rolls the same three states: `BulletinsPage.axaml:39-51` (`IsLoading`,
`IsBulletinsEmpty`, `HasBulletins`), `HasConversations` (MessagesPage:33,38),
`IsTemplatesEmpty`/`HasTemplates` (MessageTemplatesPage:40,44). The `TextBlock.EmptyState` style is already
shared across 12 uses and 7 pages — the visual token is centralised and the state model is not.

Introduce one `ListSurfaceViewModel` (or an interface the pages implement) exposing `IsLoading`,
`IsEmpty`, `HasItems` and one `ListSurfaceState` enum with explicit values, and one component that renders
the three states. Pages stop declaring their own triples.

**Proof.** One ViewModel test per list page asserting the triple is derived, not stored.

---

#### T-111 — One place converters are declared

| | |
|---|---|
| Size | S |
| Depends on | T-014 (rule `A030`) |
| Closes | S9-003, S9-009 |

Nine converter declarations across two page-level `UserControl.Resources`: AddEditPortPage:25-27 and
SettingsPage (five converters), **zero** in `App.axaml`. Move all nine to `App.axaml` and delete the page
copies. Rule `A030` keeps them there.

**Proof.** Source-text test: no `UserControl.Resources` in `Views/Pages/` declares a converter.

---

#### T-112 — One port-item state

| | |
|---|---|
| Size | S |
| Depends on | — |
| Closes | S9-004 |

`PortItemViewModel.cs` has `StatusIsConnected` (`:96`), `StatusIsDegraded` (`:99`), `StatusIsBusy`
(`:105`, computed as `IsEnabled && !StatusIsConnected && !StatusIsDegraded`), `StatusIsStopped` (`:108`) and
`StatusText` (`:60`), all raised together at `:216-219`. Four booleans that must stay mutually exclusive, with
one of them computed from the negation of two others.

Replace with one `PortItemState` enum (explicit values) and one projection the view switches on. The four
booleans disappear.

**Proof.** A `[Theory]` over the enum asserting exactly one view state is true for each member.

---

#### T-113 — One style for a card list and one style for a field

| | |
|---|---|
| Size | S |
| Depends on | — |
| Closes | S9-006, S9-008 |

`CardStyles.axaml:31-33` sets `ItemsControl.CardList > ItemsControl.ItemsPanel > StackPanel` Spacing=8, but
all five consumers write their own `ItemsPanelTemplate` (BulletinsPage:50+:54, MessagesPage:36+:41,
MessageTemplatesPage:44+:48, ObjectsPage:57+:61, PortsPage:37+:42) — the style is dead. Nine inline
`<Style>` blocks re-declare field metrics; `AddEditPortPage.axaml:30-39` sets `TextBlock`/`ComboBox`
`MinHeight=48` and `Margin=0,8,0,0`, and five other pages repeat variants.

Delete the five `ItemsPanelTemplate`s and let the style apply. Move the field metrics into one style in
`Styles/` and delete the nine inline blocks. `SnackbarStyleTests` shows the pattern for asserting on shipped
style text.

**Proof.** A style test asserting the setter exists once, and that no page declares `MinHeight="48"` inline.

---

#### T-114 — One template dialog flow

| | |
|---|---|
| Size | M |
| Depends on | T-095 |
| Closes | S9-010 |

Two dialog components and two view models serve one template flow:
`MessageTemplateDialogComponent.axaml` (81) + `MessageTemplateDialogViewModel` (182), and
`MessageTemplateEditDialogComponent.axaml` (75) + `MessageTemplateEditViewModel` (165), with duplicated
`NameError`/`DestinationError`/`BodyError`. Two components for one concept is two places to fix a dialog.

Collapse to one dialog with a mode (create or edit) expressed as an enum member, not a `bool`. The three
error properties become one validation result rendered by one panel.

**Proof.** A test per mode asserting the same dialog produces the right title, fields and save behaviour.

---

#### T-115 — One way to run a view handler

| | |
|---|---|
| Size | S |
| Depends on | T-014 (rule `A027`) |
| Closes | S9-007, S10-005 |

Five `async void` view handlers each carry their own `try`/`catch`: `MessageTemplatesPage.axaml.cs:79,98`,
`ConversationPage.axaml.cs:23`, `AprsSymbolPickerComponent.axaml.cs:105,149`. Add one
`SafeFireAndForget`-style helper in `Views/` (the only place `A027` permits `async void`) that logs through
`ILogger<T>` and surfaces a transient message. Every handler becomes a single call into it.

**Proof.** `A027` passes; one test per handler asserting the helper was invoked and the exception was logged
rather than swallowed.

---

## 8.8 Async — the flaky four

#### T-116 — The tile cache stops blocking a thread

| | |
|---|---|
| Size | M |
| Depends on | T-014 (rule `A028`) |
| Closes | S10-001 |

`Data/MapTiles/DatabaseTileCache.cs:98-118`: the synchronous `Find` calls `.GetAwaiter().GetResult()` on an
EF Core `QueryAsync(...)` with `CancellationToken.None`, wrapped in `catch (Exception) → return null`. It
implements BruTile's synchronous `IPersistentCache<byte[]>`.

A synchronous interface cannot be made asynchronous, so the fix is to stop blocking a thread-pool thread on
an EF query: run the query on a dedicated single-threaded channel (the `SqliteRuntimeWriter` pattern) and
have `Find` read the result through a bounded wait with a timeout, or cache-aside so the async path is
warm. Choose one, write the reason in the class comment, and register the boundary in `A028`'s allowed
list. The `catch (Exception) → null` becomes a logged, counted miss.

**Proof.** A test asserting `Find` returns a cached tile without disposing a `DbContext` from the wrong
thread, and that a miss is counted rather than swallowed.

---

#### T-117 — The beacon handler loses `async void`

| | |
|---|---|
| Size | S |
| Depends on | T-115 |
| Closes | S10-002 |

`Services/Transmission/BeaconTransmissionService.cs:180` is `private async void OnBeaconRequested`, and its
`catch` calls `Strings.Format` and reports a result. An `async void` in a service is unobservable: an
exception outside the `catch` takes the process down. Convert to a `Task`-returning handler that the
event-raiser owns, or subscribe through the same helper as T-115. `A027` allows `async void` only in
`Views/`, which this is not.

**Proof.** `A027` passes for `Services/`; a test that a throwing beacon handler is logged and does not
propagate.

---

#### T-118 — Location retirement is tracked

| | |
|---|---|
| Size | S |
| Depends on | T-116 |
| Closes | S10-003, S8-011 |

`Services/Location/LocationTrackingService.cs:150-169` does
`staleCancellation.Cancel(); _ = Task.Run(async () => { await staleLoop; staleCancellation.Dispose(); });`
— an untracked task that owns a `CancellationTokenSource`. Nothing awaits it, so disposal can race a
shutdown. Track the task, await it in `DisposeAsync`, and dispose the CTS after the await rather than inside
a detached lambda.

Separately: `LocationService.cs:44` declares `LastKnownMaxAgeSeconds = 120` and `:164-168` decides freshness,
while core `LocationCoordinator.TryGetFresh` (`:323-335`) decides it again. Core is the owner; the Android
service supplies readings only.

**Proof.** A test that disposal completes with no undisposed CTS (the analyser may suffice) and one that a
stale reading is rejected by the coordinator, not by the adapter.

---

#### T-119 — Audio stop is awaited

| | |
|---|---|
| Size | S |
| Depends on | — |
| Closes | S10-004 |

`AetherAprs.Android/Services/Platform/AudioStreamService.cs:80` starts `Task.Run(() => CaptureLoopAsync(...))`
and `:123` blocks in `captureTask?.GetAwaiter().GetResult()`. A blocking wait on a capture loop from the
disposal path is how a stop turns into a hang when the loop is mid-read. Await the task in
`DisposeAsync`, cancel first, and bound the wait with a timeout that is reported if it expires.

**Proof.** A test that stopping a session whose read is blocked completes within the bound, and one that a
timed-out stop is logged rather than silently returned.

---

## 8.9 Typing tails and final closure

#### T-120 — Every persisted enum has explicit values and a mapping test

| | |
|---|---|
| Size | M |
| Depends on | T-002, T-004 |
| Closes | T2-006, T2-007, T2-008, T7-001 |

Twenty further persisted or reported enums declare no explicit numeric values: `StorageHealthLevel`,
`KeepAliveReason`, `KeepAliveState`, `AndroidActivityState`, `AndroidForegroundState`,
`AndroidTransportState`, `AndroidPermission`, `AudioRouteKind`, `AudioTransmitBlockReason`,
`AudioTransmitState`, `GattWriteOutcome`, `PermissionKind`, `PermissionOutcome`, `PermissionPromptResult`,
`GrantStatus`, `LocalDataCategory`, `MapTileSourceFallbackReason`, `TilePackageFault`,
`BluetoothAdvertisementPublishResult`, `LocationTrackingStart`, `WakeLeaseDecision`,
`OutboxTransitionOutcome`, `DeliveryTrigger`, `BroadcastFailure`, and `DiagnosticSeverity` (which is
written as `(int)` into the shipped support report at `RedactedSupportReportService.cs:120`).

Assign explicit values, then write **one** mapping test per enum. Ten lines each. No test in the suite
asserts any persisted enum's numeric mapping today — `Enum.GetValues` appears three times in tests and none
is a mapping assertion; `Enum.IsDefined` never appears. That absence is the finding.

Also in this task: the six unjustified null-forgiving sites (`BeaconTransmissionService.cs:244,333`;
`LocationCoordinator.cs:341`; `ApplicationStartup.cs:103,113,221`) and the seven in view models
(`ViewModelBase.cs:73`; `MapViewModel.cs:92,94`; `ObjectDetailsViewModel.cs:185,201`;
`DownloadOfflineMapViewModel.cs:231`). Each gets a justification comment on the line above, or the state is
made impossible instead.

**Proof.** The mapping tests, plus `CA1008`/`CA1028` raised to warning in `.editorconfig` with a comment
naming this task.

---

#### T-121 — Delete what nothing reaches, and close the ledger

| | |
|---|---|
| Size | M |
| Depends on | every task above |
| Closes | S3-003, S3-004, S5-001, S7-005 … S7-012, S8-001, S8-007, S10-005 |

**Delete, in one commit each:**

1. The twelve single-implementation-and-one-caller interfaces: `IBeaconTransmissionService`,
   `IBeaconStateStore`, `IStorageHealthMonitor`, `IDatabaseMaintenanceWorker`, `ISupportReportBuilder`,
   `IApplicationStartup`, `IPermissionGrantRechecker`, `IPortPermissionPrompter`, `IBluetoothLeChunkWriter`,
   `IMapTileSourceService`, `IOfflineTilePackageDownloader`. **Keep `IPermissionPromptHost`** — it is the
   seam the queue needs.
2. The dead API: `PortSession.CanFire`/`PermittedTriggers`/`Fire` (only `TryFire` is used),
   `DigipeatDecisionLog.GetCounts()`, the two counters duplicated on both `IDigipeaterService:76,80` and
   `IDigipeatRouter:90,94`, the two identical `Unsupported*` stubs.
3. The two duplicate `AppDataDirProviderService` types — one survives, in the core.
4. The three fully-swallowing catches: `DynamicBeaconingViewModel.cs:235`, `SupportViewModel.cs:100`,
   `SymbolSelectorViewModel.cs:107`. Each becomes a logged failure with a user-visible outcome.
5. The nine dangling issue markers that reference a tracker not in this repository: `(M9)`
   `BeaconService.cs:264,441,540`; `(H3)` `LocationTrackingService.cs:135,276,308`; `(M7)`
   `KeyboardInsetsService.cs:48`; `(M6)` `BeaconConfig.cs:43`; `(M2)` `SymbolCode.cs:351`; `(M5)`
   `PacketRecordMapper.cs:17,41`; `(H4 fix)` `ConfigurationService.cs:649`. Either the finding is fixed or the
   marker is deleted; a comment pointing at nothing is worse than no comment.
6. The ten `#pragma warning disable` regions in Android. Each is either fixed or carries an expiry reason;
   the `CS8602` ones hide the nullable state T-120 addresses.

**Then close the phase:**

7. `A024`'s allowance list is empty — every oversized file has been split.
8. `docs/audits/deslop-ledger.md` is fully marked: closed with a hash, or `Deferred` with a reason. No
   silent rows.
9. `AGENTS.md`, `README.md` and `docs/ROADMAP.md` describe what now exists. The roadmap's `Decisions` count
   matches the corpus.
10. `dotnet build` zero warnings; full suite green; `pre-commit run reuse-lint-file --all-files` passes.

**Done when.** The ledger has no open rows without a reason, and the report names every remaining deferred
finding with the condition that would reopen it.
