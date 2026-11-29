<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Settings storage baseline

A factual inventory of what the application persists in the JSON settings file and
what it persists in the SQLite database, plus the defects that fall out of the current
split. This document is a baseline for deciding where each setting should live.

Nothing here proposes a code change beyond the fix guide in the last section; it
describes the code as it is today.

---

## 1. Conclusions

1. There are exactly two persisted stores and they are mechanically unrelated.

   - `appsettings.json` in the **user-accessible** app data directory, owned by
     `ConfigurationService` (one immutable `AppSettings` snapshot).
   - `aetheraprs.db` in the **app-private** app data directory, owned by
     `SqliteRuntimeWriter` / `SqliteRuntimeReader` and the domain stores.

2. Each store has its own versioning, validation, and failure behaviour. The JSON
   file has an explicit `SchemaVersion` plus a migration pipeline; the database uses
   EF Core migrations. Neither knows about the other.

3. **Credentials already live in the database on purpose.** The APRS-IS passcode is
   stored through `ISecretProtector` in the private-directory database. The JSON file
   sits in a user-accessible directory and holds no secrets.

4. **`BeaconComment` is defined twice with different semantics**, and the JSON copy is
   silently overridden for scheduled beacons (see defect B1). This is the clearest
   existing overlap and the strongest candidate to consolidate.

5. **Station identity is split from dynamic beacon configuration.** The station
   callsign, SSID, symbol, position format, digipeater path, and the JSON beacon
   comment live in JSON; the dynamic-beacon intervals, speed thresholds, course-change
   threshold, minimum distance, and per-mode comment live in the database. Beaconing
   therefore reads from both stores at once.

6. **Ports are database-native.** They have GUID identity, a mutable set, and a
   discriminated type tree (APRS-IS / KISS / AFSK) that maps cleanly onto relational
   rows. Message templates are a simple ordered list and currently stay in JSON.

7. **Validation is split unevenly.** Some `Aprs` fields are validated in the shared
   model (`SettingsValidation`), and others are validated only in the settings
   ViewModel, so a hand-edited or legacy file can carry values the UI would reject
   (see defect B3). The dynamic-beaconing parameters are not validated anywhere
   (defect B2).

8. **Repository boundary.** `AGENTS.md` forbids feature services and ViewModels from
   touching EF directly; anything moved into the database needs a store interface,
   not a `DbContext` call.

---

## 2. Where each operator setting lives today

### 2.1 Configuration inventory

| Setting | Store | Mechanism / notes | Sensitivity |
|---|---|---|---|
| `SchemaVersion` | JSON | Explicit version for the migration pipeline | Low |
| `Aprs.Callsign` | JSON | Validated 1-6 alphanumeric, uppercased | Low |
| `Aprs.Ssid` | JSON | Validated 0-15 | Low |
| `Aprs.SymbolTableCharacter` | JSON | Validated enum; JSON name differs from C# name | Low |
| `Aprs.SymbolCodeCharacter` | JSON | Validated printable ASCII 33-126 | Low |
| `Aprs.SymbolOverlayCharacter` | JSON | Nullable printable ASCII 33-126 | Low |
| `Aprs.PacketRetentionDays` | JSON | Validated 1-3650; drives DB cleanup | Low |
| `Aprs.PacketRetentionMaxRows` | JSON | Validated 1-5,000,000; drives DB cleanup | Low |
| `Aprs.DisplayTimeRange` | JSON | Enum preset (hour/day/week/month/all/custom) | Low |
| `Aprs.CustomDisplayTimeRangeHours` | JSON | **Not validated** at model level | Low |
| `Aprs.LoadHistoryOnStartup` | JSON | Boolean | Low |
| `Aprs.MessageMaxRetries` | JSON | **Not validated** at model level | Low |
| `Aprs.MessageRetryTimeoutSeconds` | JSON | **Not validated** at model level | Low |
| `Aprs.MessageExpiryMinutes` | JSON | **Not validated** at model level | Low |
| `Aprs.ShowMessageTextInNotifications` | JSON | Privacy default false | Medium (privacy) |
| `Aprs.AutoAcknowledgeMessages` | JSON | Boolean | Low |
| `Aprs.EnableDigipeater` | JSON | Global digipeater switch (per-port `AllowDigipeat` is in DB) | Low |
| `Aprs.DigipeaterInsertCallsign` | JSON | Boolean | Low |
| `Aprs.DigipeaterRespondToWide1` | JSON | Boolean | Low |
| `Aprs.DigipeaterRespondToWide2` | JSON | Boolean | Low |
| `Aprs.DigipeaterRespondToTrace` | JSON | Boolean | Low |
| `Aprs.EnableAprsIsToRfGate` | JSON | Boolean | Medium (transmit) |
| `Aprs.AprsIsToRfAllowlist` | JSON | Free-text list; parsed at use time | Medium (transmit) |
| `Aprs.EnableRfToAprsIsGate` | JSON | Boolean | Medium (transmit) |
| `Aprs.BeaconComment` | JSON | 43-char limit enforced **only** in the ViewModel; **overridden for scheduled beacons** (B1) | Low |
| `Aprs.PositionFormat` | JSON | Enum uncompressed / compressed / Mic-E; not validated | Low |
| `Aprs.DigipeaterPath` | JSON | Free text; format validated only in the ViewModel | Low |
| `Map.TileSource` | JSON | Enum online OSM / offline MBTiles | Low |
| `Map.MbTilesFilePath` | JSON | Free text; not validated | Low |
| `Theme` | JSON | Enum system / light / dark | Low |
| `MessageTemplates.Templates[]` | JSON | Ordered list; sanitised on load (invalid destination, duplicate name dropped) | Low |
| `Logging` | JSON | **Not modelled**; host-owned; preserved verbatim on save | Low |
| `Ports[].Name`, `IsEnabled`, `IsRx`, `IsTx`, `ShowOnMap`, `AllowDigipeat` | **DB** | One row per port | Low |
| `Ports[].TypeSettings` (APRS-IS) `Server`, `ServerPort`, `Filter`, `Security` | **DB** | Per-port APRS-IS connection | Low |
| `Ports[].TypeSettings` (APRS-IS) `Passcode` | **DB** | Secret-protected via `ISecretProtector` | **High (secret)** |
| `Ports[].TypeSettings` (KISS) `Transport`, `Tcp{Host,Port}`, `BluetoothClassic{...}`, `BluetoothLe{...}` | **DB** | Nested owned rows | Low |
| `Ports[].TypeSettings` (AFSK) `PttMode`, `TxDelayMs`, `TxTailMs`, `SlotTimeMs`, `Persist` | **DB** | Modem/channel access | Low |
| `BeaconConfigs` (Walk/Drive/Custom): intervals, thresholds, min distance, `DisplayName`, `BeaconComment` | **DB** | One row per mode; unvalidated (B2) | Low |
| `BeaconingState.ActiveMode` | **DB** | Singleton row; selected mode | Low |

### 2.2 Database tables by role

| Table | Role | Holds operator settings? |
|---|---|---|
| `Ports` (+ owned APRS-IS / KISS / AFSK) | Configuration | **Yes** |
| `BeaconConfigs` | Configuration | **Yes** |
| `BeaconingState` | Configuration (selection) | **Yes** |
| `SessionState` | Runtime state | No (last lifecycle transition only; arm intent never persisted) |
| `PortSessionStates` | Runtime diagnostics | No (status, last rx/tx, retry, error) |
| `OutboxMessages` | Durable work | No (outbound message delivery state) |
| `BeaconOutbox` | Durable work | No (queued beacons with captured fix) |
| `Packets` | History/data | No |
| `MapTiles` | Disposable cache | No |

---

## 3. Full inventories

### 3.1 `appsettings.json`

Root shape (`AppSettings`): `SchemaVersion`, `Aprs`, `MessageTemplates`, `Map`,
`Theme`. The `Logging` section is not modelled; a save reads the node already on disk
and writes it back unchanged.

Defaults and limits:

- `SchemaVersion` defaults to `1`; an unversioned file is read as `0` and migrated.
  A file declaring a newer version marks the store read-only so it cannot be
  overwritten by an older build.
- `Aprs.Callsign` default `N0CALL`; 1-6 alphanumeric, uppercased.
- `Aprs.Ssid` default primary station (0); 0-15.
- Symbol default table `/`, code `[`; overlay `null`.
- `PacketRetentionDays` default 30 (range 1-3650).
- `PacketRetentionMaxRows` default 100000 (range 1-5,000,000).
- `DisplayTimeRange` default last day (`LastDay`).
- `CustomDisplayTimeRangeHours` default 12.
- `LoadHistoryOnStartup` default `true`.
- `MessageMaxRetries` default 3, `MessageRetryTimeoutSeconds` default 30,
  `MessageExpiryMinutes` default 15.
- `ShowMessageTextInNotifications` default `false`; `AutoAcknowledgeMessages` default
  `true`.
- Digipeater: `EnableDigipeater` false, `InsertCallsign` true, `RespondToWide1` false,
  `RespondToWide2` true, `RespondToTrace` false.
- Gating: both directions off by default; `AprsIsToRfAllowlist` null (no restriction).
- `BeaconComment` default `"Using AetherAPRS!"`.
- `PositionFormat` default compressed.
- `DigipeaterPath` default `"WIDE1-1,WIDE2-1"`.
- `Map.TileSource` default online OSM; `Map.MbTilesFilePath` default empty.
- `Theme` default system.
- Shipped sample template: name `APRS2SOTA Spot`, destination `SOTA`, body
  `"{summit} {freq} {mode} {comment}"`, with field defaults for each placeholder.

Load/save behaviour worth knowing when relocating settings:

- The file is required. A malformed file is quarantined to
  `appsettings.json.corrupt-<timestamp>` and the app starts on defaults.
- Writes are atomic (temp file then move). A backup
  `appsettings.v<n>.<timestamp>.bak` is taken before a schema migration.
- In DEBUG builds, saves are written to `appsettings.Development.json`, which is then
  layered over `appsettings.json` at startup (defect B4).
- Load binds one property at a time and skips only the invalid value, so one bad field
  does not discard the rest of the file.

### 3.2 SQLite database

`Ports` common columns: `Id` (GUID), `Name` (200), `IsEnabled` (default false),
`IsRx`/`IsTx` (default true), `ShowOnMap` (default true), `AllowDigipeat` (default
true), `Type` discriminator (`aprs-is` / `kiss` / `afsk` / null).

- APRS-IS: `Server` (255), `ServerPort`, `Passcode` (32, secret-protected), `Filter`
  (256, empty means receive all). Connections are always plaintext; TLS is not offered.
- KISS: `Transport` (`tcp` / `bt-spp` / `ble`); TCP `Host` (255) + `Port`; Bluetooth
  Classic `DeviceAddress` (64) + `DeviceName` (200); Bluetooth LE `DeviceAddress` (64),
  `DeviceName` (200), `ServiceUuid`, `RxCharacteristicUuid`, `TxCharacteristicUuid`.
- AFSK: `PttMode` (0 VOX / 1 SpeakerMic), `TxDelayMs` (300), `TxTailMs` (50),
  `SlotTimeMs` (100), `Persist` (0-255, 63).

`BeaconConfigs` keyed by `Mode`: `DisplayName` (64), `SlowIntervalSeconds` (1800),
`NormalIntervalSeconds` (600), `FastIntervalSeconds` (120), `FastSpeedThresholdKmh`
(40), `SlowSpeedThresholdKmh` (5), `CourseChangeThresholdDegrees` (10, 0 disables),
`MinimumDistanceMeters` (50), `BeaconComment` (43). Seeded on first run from the
compiled Walk/Drive/Custom presets.

`BeaconingState` singleton: `ActiveMode` (default Walk).

Runtime and data tables (`SessionState`, `PortSessionStates`, `OutboxMessages`,
`BeaconOutbox`, `Packets`, `MapTiles`) are documented in the table-role matrix above;
none of them are operator configuration.

---

## 4. Fix guide

Severity is a judgement about user-visible impact, not effort. File and line
references are to the current tree.

### B1 - Duplicate beacon comment; the JSON value is silently ignored (High)

**Symptom.** The Settings page writes `Aprs.BeaconComment` to `appsettings.json`, but
scheduled beacons do not use it. `BeaconTransmissionService.CreateBeaconPacket` passes
the per-mode `BeaconConfig.BeaconComment` from the database as the explicit comment
(`BeaconTransmissionService.cs`, around line 413). `PacketFactory.CreatePositionPacket`
only falls back to `Aprs.BeaconComment` when the supplied comment is null or whitespace
(`PacketFactory.cs`, lines 50-52). Every seeded preset has a non-empty comment, so the
JSON value is unreachable for beaconing. It still applies to manually triggered
position packets.

**Why it is a defect.** Two controls with the same label change different behaviour,
and one of them has no visible effect on the primary path. An operator who edits
"beacon comment" in Settings will not see it on the air.

**Fix direction.** Decide on one owner:

- Option A (recommended): keep the comment with the beacon mode in the database, remove
  `Aprs.BeaconComment` from the settings model and UI, and let `PacketFactory` take the
  comment it is given (no silent fallback). Manual position sends then need an explicit
  comment source.
- Option B: keep a single global comment in JSON and drop the per-mode comment, letting
  all modes share it.
- Option C: keep both but make precedence explicit and visible - per-mode value wins,
  and the UI shows the effective value or disables the global field when a mode comment
  is set.

Add a regression test that asserts the transmitted beacon comment equals the value the
operator edited on the screen that claims to own it.

### B2 - Dynamic beaconing parameters are unvalidated (High)

**Symptom.** `DynamicBeaconingViewModel` writes every field through `UpdateConfiguration`
with no validation (`DynamicBeaconingViewModel.cs`, lines 408-429). The interval,
speed-threshold, course-change, and minimum-distance values accept zero or negative
numbers, and `BeaconComment` accepts any length. `AppDbContext` declares
`HasMaxLength(43)` for the comment (`AppDbContext.cs` line 277), but SQLite does not
enforce declared lengths, so longer strings are stored and then transmitted.

**Impact.** Arbitrary-length comments and nonsensical intervals reach the radio. A
negative or zero fast interval can cause a transmit storm; an over-length comment
violates the APRS comment limit.

**Fix direction.** Validate at the persistence boundary, not only in the ViewModel:

- Add validation to the `BeaconConfig` model (or a dedicated validator used by
  `BeaconStateStore`) covering: non-negative intervals with a sensible minimum,
  ordered speed thresholds (slow below fast), course-change range, non-negative
  minimum distance, and a 43-character comment limit.
- Surface the same rules as field-level errors in `DynamicBeaconingViewModel`, matching
  the pattern `SettingsViewModel` already uses.
- Add tests for each boundary, mirroring the existing
  `TooLongBeaconCommentIsRejectedAndLeavesTheSavedValue` test on the settings side.

### B3 - Validation lives in the ViewModel for some settings and the model for others (Medium)

**Symptom.** `SettingsValidation` validates callsign, SSID, symbol fields, and the two
retention values for both the file-binding document and the immutable snapshot. The
following are validated only in `SettingsViewModel`: `BeaconComment` (43 chars),
`DigipeaterPath` format, `CustomDisplayTimeRangeHours`, the message retry/timeout/expiry
values, and the MBTiles path is not validated at all. A hand-edited file, an older file,
or any non-UI writer bypasses those checks.

**Impact.** Invalid values can enter the snapshot and flow into transmission or storage
logic that assumes the UI already filtered them.

**Fix direction.** Move each rule into `SettingsValidation` and apply it from both the
`*Document` setters and the `AppSettings` record setters, exactly as the callsign and
retention values already are. Keep the ViewModel rules only for user-facing messages.
Add file-level tests that load a JSON file with out-of-range values and assert the
snapshot clamps or rejects them.

### B4 - DEBUG builds persist to the Development file and shadow the base file (Medium, dev-only)

**Symptom.** `ConfigurationService` loads `appsettings.json` (required) and then layers
`appsettings.Development.json` on top in DEBUG. `GetSettingsFilePath` returns the
Development file in DEBUG (`ConfigurationService.cs`, lines 53-56 and 481-489), so every
save writes a complete snapshot there. The base file's values are then permanently
overridden, and the pre-migration backup still copies the base file
(`BackupSettingsFile`, lines 411-434).

**Impact.** A developer who edits `appsettings.json` sees no effect after the first save,
and the two files silently diverge. Migration state can be split across both files.

**Fix direction.** Prefer writing settings to a dedicated, non-overlaid file (for
example `appsettings.user.json` layered last) in all configurations, or stop layering
the Development file over the save target. At minimum, document that Development is the
effective settings file in DEBUG and take the pre-migration backup from the same path
that saves use.

### B5 - AFSK database columns default to zero instead of the domain defaults (Low)

**Symptom.** `AfskSettingsRecord` has no defaults (`PortRecord.cs`, lines 72-86): bare
`int` properties default to 0. The domain defaults live in `AfskSettings`
(`TxDelayMs` 300, `TxTailMs` 50, `SlotTimeMs` 100, `Persist` 63). `PortRecordMapper`
re-applies the domain defaults when reading an absent AFSK block
(`PortRecordMapper.cs`, lines 151-160), so the normal save path is safe, but any row
written outside the mapper stores zeros.

**Fix direction.** Initialise the record properties to the same constants the domain
type uses, so the database and the domain cannot disagree, and add a test that a
round-trip preserves the defaults.

### B6 - Deleted beacon presets are returned from memory but never re-persisted (Low)

**Symptom.** `BeaconStateStore.Find` falls back to the compiled preset when a mode row
is missing (`BeaconStateStore.cs`, lines 91-106), and seeding only runs when the
`BeaconConfigs` table is completely empty (`AppSavedDataInitializer.cs`, lines 175-184).
If one row is deleted, the app keeps working from the compiled preset but the row never
comes back, so the database and the effective configuration differ.

**Fix direction.** Either restore the missing row on load, or seed per-mode rather than
per-table (insert any mode that is absent). Document that the presets are the source of
truth for absent rows.

### B7 - Every settings edit rewrites the whole file with no debounce (Low)

**Symptom.** `SettingsViewModel.SaveSettings` is called from every property-changed
handler and chains `UpdateAsync`, which serialises the full snapshot and rewrites the
file atomically (`SettingsViewModel.cs`, lines 504-530; `ConfigurationService.cs`, lines
537-546).

**Impact.** Typing in a text field produces many full-file writes and, on Android, avoidable
flash wear. It also produces many `SettingsChanged` notifications.

**Fix direction.** Debounce text-entry saves (keep immediate saves for toggles), or
batch updates within the ViewModel before calling `UpdateAsync` once.

### B8 - The configuration root is not disposed (Low)

**Symptom.** `ConfigurationService` builds an `IConfigurationRoot` but `Dispose` only
releases the semaphore (`ConfigurationService.cs`, lines 47-51, 112).

**Fix direction.** Dispose the configuration root in `Dispose`. With `reloadOnChange`
disabled the cost is small, but the dispose pattern should still be complete.

---

## 5. Decision notes

Use this to decide what stays in JSON and what moves to the database:

- **Keep in JSON:** values the operator edits rarely, that need no relational identity,
  that are not secrets, and that benefit from a single versioned snapshot (station
  identity, retention, gating policy, theme, map source, message templates). These
  currently need no per-row queries.
- **Keep in the database:** anything with GUID identity or a mutable collection (ports),
  anything secret (APRS-IS passcode), and anything that participates in runtime
  reconciliation or outbox processing (beacon modes, session and port state).
- **Consolidate:** `BeaconComment` (B1) is the one setting that is currently in both
  stores with conflicting precedence. Pick one owner before adding more beacon-related
  fields.
- **Migration cost:** moving a field between stores requires a migration in the target
  store (JSON `SchemaVersion` bump plus an `ISettingsMigration`, or an EF migration plus
  a one-time copy). The JSON pipeline and the EF migrations cannot share work, so plan
  each move as two steps: read from the old store, write to the new one, then remove the
  old field in a later release.
