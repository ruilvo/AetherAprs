<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0006: Rename `AfskSettings` to `SoundcardSettings`

## Status

Accepted — 2026-11-29

## Context

`AfskSettings` is the port type for soundcard operation. It holds `PttMode`, `TxDelayMs`, `TxTailMs`,
`SlotTimeMs`, `Persist` and nothing else — no mode, no baud, no tone pair. The name describes the one
mode it currently supports.

After M5 the same port type also runs 9600 baud G3RUH, which is *not* AFSK: it is scrambled baseband
FSK. A type named `AfskSettings` that carries a 9600-baud scrambler configuration is actively
misleading, and the misleading name would propagate into `IPortTypeSettings`' discriminator
(`"afsk"`), the EF entity, the mapper, the ViewModel, the view and every test.

Three options exist, and the choice has to be made *before* M2's work starts, because M2 adds fields
to this type and doing the rename afterwards means touching the same code twice.

Two facts constrain the options:

- The discriminator `"afsk"` is persisted in the port database. Existing installations have ports with
  `Type = "afsk"`.
- `PortRecordMapper.ToTypeSettings` is already defensive: unknown `record.Type` → `ReportUnusable`
  with the message "Stored port {PortName} ({PortId}) cannot be interpreted: {Reason}". A wrong
  discriminator therefore does not crash — it silently degrades the port to unusable, which is worse
  than crashing because the user sees a working-looking port with no settings.

## Decision

Rename the type in place, in M2, while adding the mode fields — one migration, one review.

Concretely:

1. `AfskSettings` becomes `SoundcardSettings`. The file moves with the type (`Configuration/
   SoundcardSettings.cs`), because the architecture baseline keys on file name.
2. New discriminator `"soundcard"`. The mapper reads **both** `"soundcard"` and the legacy `"afsk"`,
   writing `"soundcard"` from now on. Ports load unchanged from either value.
3. EF: a migration renames the settings entity/table and adds the new columns. The migration must be
   safe on an existing database — the app applies migrations at startup after copying
   `.pre-migration.bak`, and a failure there is a bricked install.
4. The legacy discriminator is kept as a read-only constant with a comment naming the ADR, not silently
   dropped. Removing it requires a second deliberate migration, which is a later decision with its own
   ADR.
5. `ModemFactory.CreateAfskModem` becomes `CreateSoundcardModem`; `OwnedPortModem(modem, "AFSK")`
   becomes `"Soundcard"` — the transport name is user-visible, so it changes with a localized string,
   not a bare literal.
6. Every test that constructs `AfskSettings` migrates in the same commit. There is no parallel
   deprecated type.

The class names `AfskModulator`/`AfskDemodulator`/`AfskModem` are **not** renamed. They implement AFSK
and one of them (the G3RUH path) is a different class. The settings type describes the *port*; the
modem classes describe the *modulation*.

## Alternatives considered

- **Keep `AfskSettings` and widen it.** Smallest diff, no migration, no test churn. Rejected: the name
  would then be a lie inside the persisted schema, and every future reader would have to know that
  "afsk" means "any soundcard mode". Names in a schema outlive the memory of why they were chosen.
- **New `SoundcardSettings` type alongside the old, with a user-facing conversion.** Two code paths
  forever, two mapper branches, two editors, and a conversion prompt nobody wants. Rejected: this is
  the codebase's own precedent for what not to do — `AprsIsSettings`/`KissSettings` have no such
  legacy twins.
- **Rename the type to something modulation-agnostic and also rename the discriminator without reading
  the old one.** Cheapest code, worst outcome: every existing port silently becomes unusable through
  `ReportUnusable`. Rejected absolutely.
- **Defer the rename to M5 when 9600 actually lands.** Rejected: M2 adds the mode field to this type,
  so deferring means editing the same type, mapper, entity and tests twice, and shipping an
  intermediate schema where a mode field has a name that cannot express the mode.

## Consequences

- Positive: the schema says what it means, and the 9600 feature does not have to explain itself.
- Positive: the rename and the new fields land as one migration, so there is one `.pre-migration.bak`
  generation to reason about instead of two.
- Negative: a wide, mechanical diff touching the configuration type, mapper, entity, factory, view
  model, view bindings, and the AFSK tests. Mitigated by doing it mechanically in a single commit
  separate from the behavioural changes of M2.
- Negative: the legacy `"afsk"` read path is permanent-looking technical debt. It is explicitly
  documented and small; the alternative is broken installs.
- Neutral: the modem class names stay. Anyone expecting `SoundcardModem` should read this ADR.

## Revisit if

The legacy discriminator read path survives two major versions without an install reporting it, at
which point a migration that rewrites stored discriminator values to `"soundcard"` and drops the
fallback is worth doing — as its own migration with its own verification.
