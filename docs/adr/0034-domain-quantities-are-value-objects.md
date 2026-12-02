<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0034: Domain quantities are value objects with TryCreate

## Status

Accepted — 2026-12-02

## Context

M1 introduces `ModemProfile` (T-015), a record carrying a symbol rate and two
tone frequencies. Today those numbers are `const` fields on `AfskModulator`
(`MarkFrequencyHz = 1200.0`, `SpaceFrequencyHz = 2200.0`, `BaudRate = 1200`) and
`AfskDemodulator` reads them directly. A profile built from bare `int`/`double`
members would repeat the same defect the ledger records as `T3-001`: a
Hz/kHz mix, a baud rate used as a frequency, and a lat/lon swap all compile.

The sample rate has the same problem from the other direction. `44100` is
invented in four audio services (`S8-007`) while the platform interfaces only
declare the property, so the value has no home and an invalid rate can reach a
DSP grid and fail late.

`AGENTS.md` already asks for validated value objects across method boundaries
("no primitive obsession across a method boundary") and for parsing rather than
validating at every caller. Three quantities are needed immediately; the rest of
the ledger's list (positions, speed, course, port id) reaches other layers and is
deliberately deferred.

## Decision

Introduce three `readonly record struct` types under
`AetherAprs/Models/Quantities/`, each carrying its unit in its name and in its
documentation:

| Type | Value | Valid range | Extra members |
|---|---|---|---|
| `Hertz` | `double` | finite, non-negative | `Hertz.Zero` |
| `BaudRate` | `int` | positive | — |
| `SampleRate` | `int` | positive | `SampleRate.FromDevice(int)`, `SampleRate.CdAudio`, `SampleRate.CdAudioHertz` |

Each type validates once, in its own construction path, and offers the
parse-don't-validate pair: `TryCreate` for input that may be bad, and `From`
(`FromDevice` for a rate reported by a platform) for input that must be good.
There is no public raw constructor and no implicit conversion from `double` or
`int` in either direction; arithmetic boundaries read `Value` explicitly, so a
unit cannot silently change by assignment.

`Hertz` and `BaudRate` replace the modulator's and demodulator's constants: the
tone pair and symbol rate become parameters supplied by the caller. Until T-015
and T-016 give them a profile to live in, `AfskModem` holds the Bell 202 defaults
as the one temporary home. `44100` becomes `SampleRate.CdAudio` everywhere, and a
source-text test keeps the literal in `SampleRate.cs` alone.

`SampleRate.FromDevice` is the only entry point for a rate that arrives as a bare
integer from a platform, so the validation happens where the platform boundary
is, not inside each DSP consumer.

## Alternatives considered

- **Raw primitives plus a `Validate` method on every consumer.** Rejected: that is
  the current state. A caller that forgets the call compiles, and the ledger's
  `T3-001` symptoms are exactly the mistakes that survive review.
- **Implicit conversions to and from `double`/`int` "for convenience".** Rejected:
  an implicit conversion restores the defect the type exists to remove; a baud
  rate assigned to a frequency would still compile.
- **A generic units-of-measure library** (F# measures, a UoM NuGet package).
  Rejected: not idiomatic C#, adds a dependency for three units, and does not
  provide the per-type `TryCreate` boundary this codebase uses.
- **One `Frequency` type for tones, symbol rates and sample rates.** Rejected: the
  units differ, and conflating them is the bug being fixed.
- **Convert every primitive now** (latitude, longitude, speed, course, altitude,
  port id, the `Geo.Coordinate` position type). Rejected for this decision:
  positions travel through the map layer and the persisted packet rows, so the
  change needs its own task and its own ADR. Recorded as `Deferred` in the
  ledger.

## Consequences

- Positive: `ModemProfile` (T-015) carries typed quantities instead of another
  primitive-obsessed record, and M4/M5 mode rows inherit the same types.
- Positive: the sample rate has one home (`S8-007` closes), and an impossible
  rate cannot reach a DSP grid.
- Positive: a test can scan the source and prove no mode constant or sample-rate
  literal escaped its home.
- Negative: every arithmetic boundary spells `.Value`; the unit is carried by the
  type, not by the number, so new code has one more thing to name.
- Negative: `default(Hertz)`, `default(BaudRate)` and `default(SampleRate)` exist
  as CLR values and do not pass validation. Values are constructed at the
  boundary and never passed inward as defaults.
- Negative: the DSP entry points lose their own range checks where the type now
  proves the range; `AfskDspTests` moved those assertions to the type's tests in
  the same change.
- Neutral: equality and hash code come from `record struct`, which is what lets
  tests compare `ModemProfile` values directly.

## Revisit if

A platform or interop API requires raw sample-rate arithmetic at a hot
per-sample boundary where reading `.Value` is measurably too slow; the answer is
still to validate once at the boundary and pass the validated type, not to
reintroduce a primitive parameter. Positions, speed, course and port identity are
revisited in their own decision, not by widening these three types.
