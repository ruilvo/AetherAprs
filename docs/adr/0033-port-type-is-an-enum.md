<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0033: Port type is an enum with explicit values

## Status

Accepted — 2026-12-02

## Context

A port's type is one closed set, but the code carried five encodings of it. The
settings hierarchy used `[JsonDerivedType]` discriminator strings even though port
configuration is stored in the database; `PortRecord.Type` stored its own strings;
the editor compared `typeof(...)` and `Type.Name`; `PortTypeDisplayName` mapped
`Type` objects to localized names; and `EnumDisplayConverter` mapped the localized
text back to a `Type`. Adding a fourth port type compiled cleanly and then persisted
`null` through the mapper's catch-all, which the next load could not interpret. The
name template's catch-all also named every unknown type "KISS Port n", after a
comment claiming that bug had already been fixed.

The JSON attributes were especially misleading: `PortConfig` and
`IPortTypeSettings` are never serialized to the settings file. The settings context
serializes `AppSettings` only, and ports live in SQLite through `PortRecordMapper`.
The discriminator strings therefore had two apparent owners and neither was the
storage path.

The port type is expensive to change after it is persisted, so the enum's values and
the storage translation both need one explicit home.

## Decision

**`PortType` is the only domain identity of a port type, and `PortRecordMapper` is
the only translation between that identity and the stored discriminator.**

1. `PortType` has explicit values `AprsIs = 1`, `Kiss = 2`, `Afsk = 3`. The values are
   pinned because a persisted or transmitted closed set must never change meaning
   when a member is reordered.
2. `IPortTypeSettings` exposes `PortType Type`; each settings record returns its own
   constant. A consumer that needs to know the kind reads `TypeSettings.Type`; a
   cast is used only where the concrete settings object is needed.
3. Port configuration is not JSON. The `[JsonPolymorphic]` and `[JsonDerivedType]`
   attributes are deleted from `IPortTypeSettings` and `IKissTransportSettings`.
   `PortRecordMapper` is the only file that contains `"aprs-is"`, `"kiss"`, `"afsk"`,
   `"tcp"`, `"bt-spp"` and `"ble"`.
4. `PortRecordMapper.TryParsePortType` parses the stored string; an unrecognized
   value is reported through `ReportUnusable` and leaves the port untyped instead of
   inventing one. `ToStorageString` switches exhaustively and throws for an unknown
   enum member. The mapper's settings switch also throws instead of writing `null`.
5. `PortTypeDisplayName.ForType` and `DefaultNameTemplate` take `PortType` and switch
   exhaustively; no arm falls back to a KISS name or an unknown label. The transport
   display map stays separate until T-011 replaces the editor's transport selection.
6. The editor selects a `PortType` for the port type and derives its three section
   projections from it. The remaining transport selection still uses `Type` and is
   migrated by T-011.

## Alternatives considered

- **Keep `[JsonDerivedType]` strings as the port identity.** They look like a
  serialization contract, but the settings file never contains a port. Keeping them
  preserves a second owner of the same strings and suggests a serialization path that
  does not exist. Rejected.
- **Keep `PortRecord.Type` as free strings and add a validating parser only.** The
  parser helps the read path, but the write path still has a catch-all that can store
  `null`, and the display map still falls back. Rejected; the enum and the throwing
  writer are needed together.
- **Store `PortType` as an integer column.** It would make the enum values the actual
  storage contract, but it requires a schema migration and rewrites existing rows for
  no behavioural gain. The stable string form already exists and the mapper owns it.
  Rejected for this decision; revisit if the record gains more closed sets and one
  integer discriminator becomes worthwhile.
- **Make `PortType` zero-based.** The existing enum example and the persisted-set
  convention use explicit one-based values; zero is also the value a defaulted enum
  carries, which would make an uninitialized value look like a real type. Rejected.
- **Keep `PortTypeDisplayName.ForType(Type?)` and add an enum overload.** Two entry
  points let a caller keep dispatching on `Type`, and the `Type` one cannot be
  exhaustive. Rejected; the port map takes the enum, and transports have their own
  temporary map.
- **Report an unknown stored type by returning an untyped port silently.** That is
  the current failure mode: the operator cannot tell a corrupt row from a port with no
  settings. Rejected; the mapper logs the reason and leaves `TypeSettings` null.
- **Add `Icom` now.** M6/T-070 owns that type. Adding it early would grow the enum
  without the settings record, the mapper arm or the editor section that make it
  usable. Rejected; the exhaustive switches make the later addition a compile error
  at every site that must change.

## Consequences

- Positive: one enum names the port types, and the compiler reports every switch that
  must learn about a new member.
- Positive: the persisted strings have one owner. The port record, the mapper and the
  tests read `ToStorageString`/`TryParsePortType` instead of repeating literals.
- Positive: an unknown stored type is visible in the log and leaves the rest of the
  port loadable; it is no longer written as `null` by a catch-all.
- Positive: the port editor no longer depends on a type name for its three port
  sections, and the JSON attributes no longer imply a serialization path that does
  not exist.
- Negative: the database still stores strings, so the enum's numeric values are a
  domain contract rather than the physical column type. Changing the physical form
  would require a migration and is deferred.
- Negative: the transport display map and the transport picker still use `Type` until
  T-010/T-011 migrate `KissTransportKind` and the editor's transport selection.
- Neutral: `PortTypeDisplayName` temporarily exposes both `ForType(PortType)` and
  `ForTransportType(Type)`. They describe two different closed sets, not two homes for
  the port type, and the second is removed with the converter in T-011.

## Revisit if

A port type is added without a settings record (for example, a receive-only virtual
port), the port configuration moves out of SQLite into a serialized document, or the
record gains enough closed sets that storing the discriminator as an integer column
becomes cheaper than the string translation.
