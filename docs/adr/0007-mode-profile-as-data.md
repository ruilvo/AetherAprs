<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0007: Mode profile as data, one soundcard port type

## Status

Accepted — 2026-11-29

## Context

Today modulation parameters are `const` in `AfskModulator`: `MarkFrequencyHz = 1200.0`,
`SpaceFrequencyHz = 2200.0`, `BaudRate = 1200`. `AfskDemodulator` reads `AfskModulator.BaudRate` to
compute samples per bit. There is no way to express a different mode, and no place a mode would be
stored if it existed.

Three modes are planned: Bell 202 AFSK at 1200 baud, HF AFSK at 300 baud with a 200 Hz shift, and
G3RUH baseband FSK at 9600 baud. They differ in far more than numbers:

| Property | Bell 202 1200 | HF 300 | G3RUH 9600 |
|---|---|---|---|
| Baud | 1200 | 300 | 9600 |
| Signal | AFSK, two tones | AFSK, two tones | Baseband FSK |
| Mark/space | 1200 / 2200 Hz | 1600 / 1800 Hz | ±4800 Hz deviation |
| Modulation index | ≈ 0.83 | ≈ 0.67 | n/a |
| Scrambler | none | none | G3RUH x^17+x^12+1 |
| Detector | correlator | discriminator | matched filter + slicer |
| Min sample rate | ≥ 8000 | ≥ 8000 | ≥ 44100 |

So a mode is a record of parameters *including a detector choice and a scrambler choice*, not just
three numbers.

Two questions follow: what shape holds this, and how does it reach persistence without adding a port
type per mode.

## Decision

**One port type, a mode profile as data.**

`SoundcardSettings` (ADR-0006) gains:

```csharp
public sealed record ModemProfile
{
    public required ModemMode Mode { get; init; }
    public required int Baud { get; init; }
    public required ModulatorKind Modulator { get; init; }   // Afsk | BasebandFsk
    public required DetectorKind Detector { get; init; }     // Correlator | Discriminator | MatchedFilter
    public double MarkFrequencyHz { get; init; }
    public double SpaceFrequencyHz { get; init; }
    public double DeviationHz { get; init; }
    public ScramblerKind Scrambler { get; init; }            // None | G3Ruh
    public required int MinimumSampleRate { get; init; }
    public required double MaxCarrierOffsetHz { get; init; }
}

public enum ModemMode { Bell202_1200, Hf300, G3Ruh_9600 }
```

and a small catalog: `ModemProfileCatalog.For(ModemMode)` returning the canonical profile. The catalog
is the single place the numbers live; nothing else hardcodes 1200, 2200, 1600, 1800, 4800 or a baud
rate. `SoundcardSettings` persists only `Mode` plus `TuneOffsetHz`; the profile is derived from `Mode`,
not stored field by field.

**Why derive rather than persist the whole profile.** Persisting every field would let a stored port
disagree with the catalog after a correction, and would require a migration every time a profile number
is tuned. Persisting the mode name means a profile correction reaches existing users — which is what
you want when the correction fixes a bug, and is reversible because the mode name carries the intent.

**The DTMF-style escape hatch is refused deliberately.** There is no "custom profile" persisted shape.
If a mode is not in the catalog it is not selectable. This keeps the number of testable configurations
finite, which is the only way the acceptance criteria in ADR-0002 through ADR-0018 mean anything.

**Where the profile is consumed.** `ModemFactory` resolves `Mode` → `ModemProfile` and passes the
profile to the modem; the modem passes it to the modulator, the demodulator, the filter designer and
the descendant choices (ADR-0002, ADR-0003, ADR-0015, ADR-0018). No `const` baud rate survives in the
modem after M1.

**Naming.** `ModemMode` values carry their numbers (`Bell202_1200`, `Hf300`, `G3Ruh_9600`) so that a
log line or a stored value is self-describing without the catalog. Enum values are explicit integers,
never implicit, because they are persisted in a column.

## Alternatives considered

- **Separate port types per mode** (`afsk-1200`, `afsk-300`, `fsk-9600`). Explicit in the database and
  trivial in the factory. Rejected: it duplicates the editor, the mapper branch, the credential
  handling, the PTT settings and the TX timing settings three times for what is one "soundcard" idea,
  and switching mode would mean recreating a port and losing its settings.
- **A persisted, user-editable profile entity** (tones, baud, deviation, TX level) with ports
  referencing it. Maximum flexibility, and it sounds like a feature. Rejected: it multiplies the
  configuration space the DSP work must be proven against, and every user-editable number is a support
  case. The evidence that this is the wrong trade-off is that the modes users care about are
  standardised to the hertz.
- **A single `ModemProfile` with an `IsAfsk` flag and nullable tone fields.** Loosely-typed and invites
  invalid combinations (a baseband modulator with tones). Rejected in favour of naming the modulator and
  detector kinds explicitly.
- **Put the profile in `settings.json` rather than the port database.** Wrong system: it is per-port
  configuration, and ADR-0006's migration already establishes the port database as its home.
- **Make the profile a `class` with validating setters, like `AfskSettings`.** Records suit immutable
  data, and a record's value equality is what lets tests compare profiles directly. Rejected in favour
  of `record`.

## Consequences

- Positive: M4 and M5 become mostly catalog rows and new detector implementations, with the modulator,
  demodulator, timing loop, offset estimator and statistics unchanged in shape.
- Positive: the modulator and demodulator become verifiably mode-agnostic, and a source-text test can
  enforce it (no `const` baud or tone frequency in `Modems/`).
- Positive: `MinimumSampleRate` lives in the profile, which is what ADR-0017 needs.
- Negative: a profile correction silently changes behaviour for existing users. That is the intended
  direction for a bug fix and the wrong direction for a preference — so a per-port override is
  deliberately *not* provided, and `TuneOffsetHz` is the only per-port DSP number.
- Negative: `record` with `required` members means the catalog must be written carefully or the type
  fails at runtime. Mitigated by a test that asserts every `ModemMode` has a catalog entry with
  consistent values (e.g. `Modulator == Afsk` implies non-zero tone frequencies).
- Neutral: `AfskSettings`' existing five fields stay exactly as they are — they describe the *link*
  (PTT, timing, persistence), not the *mode*, and that distinction survives the rename.

## Revisit if

A real need appears for a non-standard tone pair or baud rate (for example a regional HF convention or
a beacon network with unusual tones). The answer then is to add a catalog entry, not a custom editor —
and if it really must be user-editable, it becomes a new ADR superseding this one's refusal.
