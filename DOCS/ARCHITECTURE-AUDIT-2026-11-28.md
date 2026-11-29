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
| 2 | W4 remainder | Port/session lifecycle hardening |
| 3 | W5 | Settings and port-configuration ownership |
| 4 | W6 | Data layer: query shape, indexes, retention |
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

## W4 — Port and session lifecycle

**Status:** core ownership done (commit `3863260`); hardening items below open.

`SessionCoordinator` (as `IPortSessionSupervisor`) is the only component that starts
or stops a modem. `PortService` is a facade, `PortTransmitPolicy` asks the
supervisor, `PortSessionController` resolves configuration per connect.

### 4.1 — Caller cancellation token is linked into the session CTS permanently (High)

`_sessionCts ??= CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)`
(`SessionCoordinator.cs:338`, `:432`) caches the *first caller's* token for the
process lifetime. `SessionStartup` passes `IApplicationStartup`'s token
(`StartupStepFactory.cs:95-96`), which is `App._shutdownCts.Token`
(`App.axaml.cs:172`). Once that token cancels, `_sessionCts` is cancelled and never
replaced: `StopCoreAsync` early-returns when already `Stopped` with no loops
(`SessionCoordinator.cs:586-591`), so the `_sessionCts = null` at `:641-643` never
runs. Every later `StartPortAsync` creates an already-cancelled port CTS (`:483-485`),
`ReconnectLoopAsync` exits at `:749` without connecting, and the port sits
`Connecting` while intent says armed — unrecoverable without a restart.

**Fix:** never link a caller token into `_sessionCts`; recreate it when
`IsCancellationRequested`.

### 4.2 — `SessionSlot.Closing` is not reset on the failure path (Medium)

`StopCoreAsync` sets `slot.Closing = false` only after `TearDownAsync` returns
(`PortSessionManager.cs:471-479`). If `TearDownAsync` throws past its internal catch,
`Closing` stays `true` and every future `SendAsync` returns `NotRunning` for a port
that starts fine afterwards.

**Fix:** reset in `finally`.

### 4.3 — Disposal race leaks a started modem (High)

`PortSessionManager.DisposeAsync` cancels `_disposalCts`, snapshots running ports via
`StopAllAsync` (`PortSessionManager.cs:175-179`), then clears `_slots` (`:254-260`).
A `StartAsync` that already passed `ThrowIfCancellationRequested` (`:286`) and is
inside `CreateModemAsync` can call `modem.Start()` and install `slot.Session`
(`:298-326`) *after* that snapshot. The slot is then dropped without `TearDownAsync` —
socket, read loop and audio capture keep running.

**Fix:** re-check `_disposalCts.IsCancellationRequested` / `_disposed` inside the lock
before installing the session, and tear down if set.

### 4.4 — CTS disposed while a loop may still hold its token (Medium)

`StopPortAsync` cancels, waits `StopOneAsync` against a 10 s deadline, then calls
`portCts?.Dispose()` unconditionally (`SessionCoordinator.cs:371-376`); `StopCoreAsync`
does the same (`:634-637`). After a deadline expiry the loop is still inside
`_delayAsync(delay, cancellationToken)`, whose `Task.Delay` registers on the now
disposed token → `ObjectDisposedException` on an unobserved task.

**Fix:** dispose only when `loop.IsCompleted`, or don't dispose these CTSs.

### 4.5 — Start-up is single-shot and terminal on cancellation (Medium)

`ApplicationStartup.RunAsync` caches `_run` even when the run was cancelled
(`ApplicationStartup.cs:68-71`); `SessionStartup` arms only from that one run
(`SessionStartup.cs:60-76`). An interruption during launch permanently leaves the
session disarmed with no retry.

**Fix:** don't cache a cancelled run, or make the "sessions" step independently
retryable.

### 4.6 — `SessionCoordinator.InitializeAsync` is destructive and unguarded (Medium)

`:263-292` clears `_ports` and resets `_intent`/`_state` with no "already
initialized / running" guard, and the reset is then persisted by the first
`PublishTransition`. 

**Fix:** make it idempotent.

### 4.7 — A single failed transmit arms a permanent retry loop (Medium)

`PortTransmitPolicy.SendAsync` calls `_supervisor.StartPortAsync` for one packet
(`PortTransmitPolicy.cs:67-69`), which permanently arms intent and starts a
5-minute-backoff reconnect loop (`SessionCoordinator.cs:337`, `:742-813`);
`PortService.SendPacketAsync` then throws `InvalidOperationException` *after* that arm
(`PortService.cs:311-314`). A failed beacon leaves an invisible permanent retry loop
the operator never requested.

**Fix:** split `EnsureConnectedOnceAsync` from `ArmAndSuperviseAsync`.

### 4.8 — Ports keep-alive reason is never acquired on the start-up path (High)

`SessionStartup.StartAsync` arms sessions by calling the coordinator directly
(`SessionStartup.cs:75`). `KeepAliveReason.Ports` is acquired *only* inside
`PortService.SyncKeepAliveAsync`, called from `AddPortAsync`/`UpdatePortAsync`/
`SetPortEnabledAsync`/`SendPacketAsync`/`StopAllPortsAsync` (`PortService.cs:132`,
`:196`, `:266`, `:319`, `:340`) — never from start-up. On a cold launch with an
enabled port the supervisor connects modems while no foreground-service hold exists,
so Android may kill the process mid-session. `ApplicationSessionControl` releases the
same reason unconditionally (`ApplicationSessionControl.cs:139-142`), so three
components own one hold.

**Fix:** derive the hold from `ISessionStatusSource.Ports` inside one owner
(subscribe to `StateChanged`), not from `_sessionManager.RunningPortIds` polled by
`PortService`.

### 4.9 — Telemetry mutates session state (Low)

`ApplyPortUpdate` (`SessionCoordinator.cs:841-871`) inserts a `Stopped` status for a
port the coordinator never saw (`:848-855`) and re-runs `UpdateAggregateStateLocked`
per observation under `_gate`. Combined with `SessionStateStore.SaveAsync`'s
row insert/delete (`SessionStateStore.cs:68-96`), a per-packet status row can be
written.

**Fix:** the coordinator accepts telemetry as read-only input, and only owns rows for
ports it supervises.

### 4.10 — No liveness check on a `Connected` session (Low)

The only fault source is `modem.ReceiveError` (`PortSessionManager.cs:288-294`); a
silently dead TCP connection keeps the port `Connected` forever with its reconnect
task completed, so no reconnect is ever attempted.

**Fix:** a keep-alive or read-idle timeout that faults the session.

### 4.11 — Dead and duplicated port surface (Low)

- `IPortSessionManager.RemoveAsync` (`IPortSessionManager.cs:221`) has no production
  caller; a deleted port's `SessionSlot` (gate semaphore, `Generation`,
  `LastConnectionProgress`) survives until process exit.
- `IPortService.StopAllPortsAsync` (`IPortService.cs:38`) has no production caller —
  the real stop is `IPortSessionSupervisor.StopAllPortsAsync`
  (`ApplicationSessionControl.cs:157`).
- `PortService.GetDroppedPacketCount`/`GetDroppedForwardCount`/`GetConnectionProgress`
  (`PortService.cs:100-108`) are pass-throughs duplicating `IPortServiceTelemetry`.
- `NullPortServiceTelemetry` plus the `portService as IPortServiceTelemetry ?? throw`
  cast (`SessionCoordinatorTelemetryBridge.cs:46-47`) is a two-type downcast dance; a
  separate `IRuntimePortTelemetry` DI registration removes it.
- `PortService.DisposeAsync` disposes container-owned singletons —
  `_ingestPipeline.DisposeAsync()` and `_digipeatRouter.DisposeAsync()`
  (`PortService.cs:421-423`) — then unsubscribes `PacketStored` *after* the pipeline is
  disposed (`:422`); the DI provider disposes both again
  (`ServiceProviderFactory.cs:229`, `:234`).
- `PortSessionManager.DisposeAsync` checks `_disposed` under lock but sets it only at
  `:259`, so two concurrent disposals both run `StopAllAsync`; `_disposalCts` (`:40`)
  is never disposed.
- `SessionStartup` depends on the concrete `SessionCoordinator` (`SessionStartup.cs:42`)
  rather than `IPortSessionSupervisor`, so the published seam is not the one start-up
  uses.

### 4.12 — Unprotected fan-out (Medium)

`PortService.RaisePacketTransmitted` has no `try/catch` (`PortService.cs:376-380`)
while `OnPacketStored` and the manager's raise do (`:354-366`,
`PortSessionManager.cs:589-598`). A throwing `PacketTransmitted` subscriber makes
`SendPacketAsync` report failure for a packet that was transmitted, and the digipeat
path records it as a failed transmission (`DigipeatRouter.cs:310-329`).

### 4.13 — Port toggle is fire-and-forget and reverts by inverting (Medium)

`PortItemViewModel.OnIsEnabledChanged` fires `_ = HandleToggleAsync()` from a property
setter (`PortItemViewModel.cs:201-208`). On failure it reverts the checkbox by
inverting the toggle (`:226-230`) instead of re-reading the persisted value — but
`SetPortEnabledAsync` may already have persisted and started/stopped the session
before the exception, so the UI shows one value while the DB and runtime show
another. Same for `IsShowOnMap` (`:210-216`, `:234-248`).

**Fix:** the toggle command calls the owner, then re-projects from
`ISessionStatusSource` / the configuration snapshot.

---

## W5 — Settings and port-configuration ownership

**Status:** open (Job 3)

### 5.1 — Lost update in `PortConfigurationService`; DB contradicts runtime (High)

`SetEnabledAsync` reads a full snapshot with `Find(id)` *before* the lock
(`PortConfigurationService.cs:131`), builds `desired` (`:142`), and
`PortRegistry.SaveAsync` rewrites every column (`PortRegistry.cs:41-52`). Then only
`IsEnabled` is patched in memory (`:145-149`). An interleaved `UpdateAsync` (which
calls `CopyPortProperties`, `:95`) leaves memory with the new settings and the DB
with the pre-edit settings: the running modem uses the new config, the next launch
loads the old one. Identical bug at `:160-181` (`SetShowOnMapAsync`).

`PortService.UpdatePortAsync` (`PortService.cs:139-154`) contributes the mirror case:
`AddEditPortViewModel.SaveAsync` writes
`config.IsEnabled = _existingConfig.IsEnabled` from a snapshot taken when the editor
opened (`AddEditPortViewModel.cs:386`), so saving an edit silently reverts a toggle
made in the meantime while `PortService` stops/starts the session from the new state.

**Fix:** one mutation primitive (`Apply(id, Action<PortConfig>)`) that runs
read-modify-persist-publish under one lock, and persistence that writes only changed
fields.

### 5.2 — `CopyPortProperties` omits `CredentialsUnavailable` (Low)

`PortConfigurationService.cs:186-197` drops that flag from the in-memory port while
the DB keeps it (`PortConfig.Clone` copies it, `PortConfig.cs:66-77`).

### 5.3 — `AprsSettingsDocument` duplicates every snapshot default (Medium)

Only the two retention values reference the shared constants
(`AprsSettingsDocument.cs:54`, `:60`); everything else is a literal copy
(`:62-98`). `ConfigurationService.BindSettings` binds into the document, so *its*
literals — not the record's — decide what a partial or unversioned file produces
(`ConfigurationService.cs:197-209`, `:244-294`).

**Fix:** have each document read its defaults from the record type
(`new AprsSettings()`, `new MapSettings()`, …), or drop the document layer and let the
record's `init` accessors do validation.

### 5.4 — `MessageMaxRetries` UI default is 5, persisted default is 3 (Medium)

`SettingsViewModel.cs:98` says `= 5`; `AprsSettings.cs:128` and
`AprsSettingsDocument.cs:68` say `3`. The initializers in `SettingsViewModel` are all
dead: the constructor populates every field from `_configurationService.Current` while
`_isInitializing = true` suppresses auto-save (`:38`, `:225`, `:508`).

**Fix:** delete every initializer in `SettingsViewModel`; the snapshot is the only
source.

---

## W6 — Data layer: query shape, indexes, retention

**Status:** open (Job 4)

What is already sound: `SqliteRuntimeWriter` genuinely serializes (one bounded
channel, single worker, `BEGIN IMMEDIATE` plus retry only when no transaction was
acquired — `SqliteRuntimeWriter.cs:164-216`), and `SqliteRuntimeReader` enforces
no-tracking, read-only, materialized results (`SqliteRuntimeReader.cs:28-44`). No
feature service or ViewModel touches `AppDbContext` (only `Data/**`; the two "hits" in
`PortService.cs`/`MessageService.cs` exist only as fixtures in
`ArchitectureBoundaryTests.cs:51-52`).

### 6.1 — `NewestPerStation` is a correlated `MAX(Id)` subquery with no index (High)

`PacketQueryService.cs:265-268` runs
`packets.Id == packets.Where(station).Max(inner => inner.Id)`; the indexes are
`(SourceBase, SourceSsid)` and `(SourceBase, SourceSsid, Timestamp)`
(`AppDbContext.cs:157`, `:164`) — neither can answer `MAX(Id)`. SQLite evaluates the
subquery per row over `packets`, i.e. O(n²)-ish at the 100 k cap. Callers:
`PacketsViewModel.LoadPacketsAsync` on every refresh (`PacketsViewModel.cs:171`),
map rebuilds (`ReceivedBeaconsMapLayerService.cs:296`),
`GetMostRecentPositionPacketsAsync` (`PacketQueryService.cs:49`).

**Fix:** `GROUP BY SourceBase, SourceSsid … MAX(Id)` in one pass, or add
`(SourceBase, SourceSsid, Id)`; ideally a `LatestStation` projection table.

### 6.2 — Every query materializes full entities with all ten owned types (Medium)

`GetLatestAsync` (`PacketQueryService.cs:303-305`) returns whole `PacketRecord` rows
joined across Position/Message/Status/Weather/Telemetry/Capabilities/Object/Item/
Bulletin owned tables, including `RawFrameHex` (512 chars) and `RawInfo`.
`GetPositionTrailPacketsAsync` does this for up to 5 000 rows (`:85-99`) on every map
rebuild; `SearchStationsAsync` pulls `limit * 10` full rows into memory to de-duplicate
client-side (`:209-239`).

**Fix:** project to the columns each consumer needs.

### 6.3 — Missing indexes for name-based lookups (Medium)

`FilterByObjectName` (`PacketQueryService.cs:294-297`),
`GetMostRecentObjectsAsync`/`ItemsAsync` (`:106-127`) and `SearchStationsAsync`'s
`StartsWith` on `Object.Name` have no index on `Object_Name`/`Item_Name`
(`AppDbContext.cs:210-236`).

**Fix:** index the owned name columns.

### 6.4 — Display time-range filtering is applied after the query limit (Medium)

`GetMostRecentPacketsAsync` has no cutoff parameter, so `DisplayTimeRange` /
`LoadHistoryOnStartup` filtering happens in memory over at most one row per station
(`PacketsViewModel.cs:165-189`) and over `limit 1000/5000`
(`ReceivedBeaconsMapLayerService.cs:300-321`, `:359-360`). Selecting "last month"
silently shows only the newest per station.

**Fix:** push `cutoff` into the query so the `(Timestamp)` index does its job.

### 6.5 — Blocking sync-over-async on the serialized writer (Medium)

`DatabaseTileCache.Add/Find/Remove/PruneIfDue` call
`writer.EnqueueAsync(…).GetAwaiter().GetResult()` (`DatabaseTileCache.cs:81`, `:107`,
`:127`, `:170`). Every tile fetch occupies a thread-pool thread waiting on the single
writer; a pan/zoom burst starves the pool and, because the queue is only 128 deep
(`SqliteRuntimeWriter.cs:66`, `:71-75`), excess tiles are rejected as
`SqliteWriteQueueFullException` and silently logged at Debug (`DatabaseTileCache.cs:86`).

**Fix:** an async post-write path (BruTile has an async `IPersistentCache` variant) or
a dedicated unbounded tile writer.

### 6.6 — Two stacked retry layers (Low)

The writer already retries `SQLITE_BUSY/LOCKED` five times with a 30 s busy timeout
(`SqliteRuntimeWriter.cs:49`, `:208-215`, `AppDbContext.cs:59`), yet
`PacketIngestPipeline.TryStorePacketAsync` retries the same codes again
(`PacketIngestPipeline.cs:170-217`). Worst case a single packet holds the ingest
consumer for minutes, and the consumer is also the sole ordering guarantee for stored
packets.

**Fix:** the writer owns contention retries; the pipeline only decides publish/drop.

### 6.7 — Retention errors are swallowed and reported as success (Low)

`CleanupOldPacketsAsync` catches everything (`PacketStorageService.cs:259-262`), then
`DatabaseMaintenanceWorker.RunOnceAsync` logs "Packet retention maintenance completed"
(`:119-120`) regardless. A permanently failing sweep is invisible.

**Fix:** return a result or rethrow, and let the worker log the failure.

### 6.8 — Retention reads the config snapshot twice (Low)

`PacketStorageService.cs:203` and `:206` each dereference `configurationService.Current`;
a concurrent save can apply a new retention window to rows filtered by the old one.

### 6.9 — Age-based prune sorts the whole candidate set per batch (Low)

`DeleteOldestEligibleBatchAsync` (`PacketStorageService.cs:265-283`) orders by
`(Timestamp, Id)` while filtering on an owned-type join, so SQLite sorts the whole
candidate set per batch; with `CleanupBatchSize = 250` and 100 k rows this is many
full sorts inside the single writer, blocking ingest.

**Fix:** chunk on `Id` ranges instead of timestamp order, or add a covering index.

### 6.10 — `BeaconOutboxStore.PruneTerminalAsync` uses an unindexed column (Low)

`:296-305` deletes by `UpdatedAt <= cutoff`, but only `Status` and `ExpiresAt` are
indexed (`AppDbContext.cs:294-296`).

**Fix:** index `(Status, UpdatedAt)`.

### 6.11 — Receipt vs protocol time is lost on round-trip (Medium)

`PacketRecordMapper.MapToPacket` rebuilds `Timestamp` from `record.PacketTimestamp` —
the *protocol* timestamp, nullable (`PacketRecordMapper.cs:232-234`) — never from
`record.Timestamp` (receipt). Every consumer of `MapToPacket`
(`ObjectService.cs:98`, `BulletinService.cs:85`) therefore sees protocol time or
`null`, while the query API shows receipt time.

**Fix:** expose both, named `ReceivedAt` and `ReportedAt`.

### 6.12 — `MapToPacket` does not restore `Format`, `Precision`, or `Path` (Medium)

Only `RawFrameHex`/`RawPath` are restored via `with` (`PacketRecordMapper.cs:381-385`);
`Format` falls back to `PositionPacket.Format = Uncompressed`
(`PositionPacket.cs:16`) and `Precision` to `0`. Any consumer that re-serializes a
record-derived packet emits an uncompressed body. `SourceSsid`/`DestinationSsid` also
round-trip `null` SSID as `0` through `Callsign` (`:229-230`).

**Fix:** persist `Format`/`Precision`, or parse `RawInfo` instead of trusting defaults.

### 6.13 — Live vs reloaded inbound message timestamps diverge (Low)

`HandleIncomingMessage` stamps the bubble with protocol time (`MessageService.cs:554`),
while `LoadMessagesAsync` uses stored receipt time (`:1184`). A message reloads into a
different position in the thread than it appeared live.

### 6.14 — Unknown persisted discriminators silently lose settings (Low)

`PortRecordMapper.ToTypeSettings` returns `null` for any `Type` other than
`aprs-is`/`kiss`/`afsk` (`:131-161`), and an unrecognized KISS transport written as
`string.Empty` round-trips to `KissSettings { Transport = null }` (`:93-99`,
`:164-197`). A hand-edited row becomes an unusable port with no diagnostic.

### 6.15 — `AfskSettingsRecord` has no defaults (Low)

`PortRecord.cs:69-83` bare `int`s default to 0; domain defaults exist only in
`AfskSettings` and are re-applied on read (`PortRecordMapper.cs:151-158`), so any
non-mapper write persists zeros (e.g. slot time 0).

### 6.16 — `BeaconStateStore.Find` falls back to compiled presets (Low)

`BeaconStateStore.cs:92-105`; seeding only runs when the whole table is empty
(`AppSavedDataInitializer.cs:177`). Behaviour and database silently diverge for a
deleted modem row.

### 6.17 — `UtcDateTimeValueConverter` normalizes but does not reject local values (Low)

`:23-24` calls `ToUniversalTime()` on any non-UTC `DateTime`, so a `DateTime.Now`
written by a future caller is silently converted instead of throwing. Only
`DesignData.cs:214` uses local now. Worth an assert in the writer.

Migration/model drift: none found. Snapshot and the latest migration designer agree
exactly.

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
