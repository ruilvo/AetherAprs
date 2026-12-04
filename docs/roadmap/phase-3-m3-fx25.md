<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Phase 3 — M3: FX.25

[Back to the roadmap](../ROADMAP.md)

**Goal.** Decode FX.25 frames transparently on receive; transmit FX.25 on soundcard ports when the
operator opts in.

**Why third.** Structurally the cheapest real win. `HdlcDeframer` is baud-agnostic and already returns
the AX.25 payload at a clean boundary, so FX.25 is a wrapper above HDLC and below the parser. It also
improves the value of M1 immediately: forward error correction reduces the frame error rate on exactly
the marginal channels M1 is tuned for.

**Persisted change.** One nullable column on the soundcard settings row for the transmit preference.

**Depends on.** T-015 (the profile has a detector and a mode), T-021 (statistics can carry a corrected
byte count), T-022 (the channel model is how the improvement is measured).

---

#### T-038 — The FX.25 correlation tag

| | |
|---|---|
| Size | S |
| Depends on | T-021 |
| Closes | — |
| ADR | ADR-0013 |

**Files.** new `AetherAprs/Modems/Fx25/Fx25CorrelationTag.cs`

**Do exactly this.**

1. `Fx25CorrelationTag` — a `readonly record struct` wrapping the 64-bit tag, with
   `static Fx25CorrelationTag For(Fx25BlockSize)` and `bool Matches(ReadOnlySpan<byte>)`.
2. `Fx25BlockSize` — enum with explicit values for the standard sizes this product supports, each
   carrying its payload byte count and parity byte count as data in a descriptor table (not as a
   `switch` with magic numbers).
3. The tag table is data. No arithmetic that invents a tag.

**Write these tests first.** `AetherAprs.Tests/Modems/Fx25/CorrelationTagTests.cs`

- `EverySupportedBlockSize_HasADistinctTag` — two block sizes must never share a tag.
- `ATagIsRecognisedOnlyAtItsOwnLength` — a truncated tag is not a match.

**Done when.** Both tests pass and the tag table lives in one file.

---

#### T-039 — The Reed–Solomon codec

| | |
|---|---|
| Size | M |
| Depends on | T-038 |
| Closes | — |
| ADR | ADR-0013 |

**Files.** new `AetherAprs/Modems/Fx25/ReedSolomonCodec.cs`

**Do exactly this.**

1. `ReedSolomonCodec` over GF(2^8) with the field polynomial FX.25 uses, `Encode(ReadOnlySpan<byte>)`
   and `TryDecode(ReadOnlySpan<byte>, Span<byte>, out int correctedBytes)`.
2. `TryDecode` returns **false** when the error count exceeds the parity limit. It must never return a
   frame it is not sure of — a corrupt frame with a passing FCS is the worst possible outcome.
3. Report the corrected byte count through the return value, not a property; the caller puts it in
   `ModemStatistics.Fx25CorrectedBytes`.

**Write these tests first.** `AetherAprs.Tests/Modems/Fx25/ReedSolomonCodecTests.cs`

- `RoundTrip_IsBitIdentical` — 500 pseudo-random payloads, seeded.
- `HalfTheParityInErrors_IsCorrected` — inject `parity / 2` byte errors at known positions; assert
  true and the corrected count.
- `OneMoreThanHalfTheParity_IsRejected` — assert **false**. This is the safety property.
- `AGoldenVector_MatchesAnIndependentEncoding` — the committed vector from ADR-0029.

**Do not.** Do not "best-effort" decode beyond the limit. Do not swallow a failure into a warning.

**Done when.** Four tests pass, including the rejection case.

---

#### T-040 — FX.25 receive, always on

| | |
|---|---|
| Size | M |
| Depends on | T-039 |
| Closes | — |
| ADR | ADR-0013 |

**Files.** new `AetherAprs/Modems/Fx25/Fx25Decoder.cs`, `AetherAprs/Modems/Afsk/AfskModem.cs`

**Do exactly this.**

1. `Fx25Decoder.TryUnwrap(ReadOnlySpan<byte>, out ReadOnlySpan<byte>, out int correctedBytes)`.
2. `AfskModem`'s receive path tries plain AX.25 first and falls back to FX.25 **after** the FCS check
   fails, not before: a plain frame must never pay the decode cost, and a valid plain frame must never
   be interpreted as an FX.25 wrapper.
3. There is no setting for receive. It can only help, and a setting for something that can only help is
   a question the operator cannot answer.
4. `FramesRejectedByFcs` increments only when both paths fail.

**Write these tests first.** `AetherAprs.Tests/Modems/Fx25/Fx25DecoderTests.cs`

- `APlainFrame_IsPassedThroughUnchanged`.
- `ACorruptedPlainFrame_IsNotMisreadAsFx25` — a frame whose FCS fails and whose first bytes happen to
  match no tag returns a rejection, not a wrong payload.
- `AnUnknownTag_IsTreatedAsPlain` — never swallowed.
- `ACorrectedFrame_IncrementsTheCorrectedCount`.

**Done when.** Four tests pass; a soundcard port decodes a plain and an FX.25 frame from the same
channel model without a setting change.

---

#### T-041 — FX.25 transmit, opt-in and off by default

| | |
|---|---|
| Size | M |
| Depends on | T-040 |
| Closes | — |
| ADR | ADR-0014 |

**Files.** new `AetherAprs/Modems/Fx25/Fx25Encoder.cs`, `AetherAprs/Configuration/SoundcardSettings.cs`,
`AetherAprs/Modems/Afsk/AfskModem.cs`, `AetherAprs/Data/Mappers/PortRecordMapper.cs`,
`AetherAprs/Data/Entities/PortRecord.cs`

**Do exactly this.**

1. `Fx25Encoder.Wrap(ReadOnlySpan<byte> ax25Frame)` returns tag + payload + parity.
2. `Fx25Settings` — a `sealed record` nested on `SoundcardSettings`, holding `bool TransmitEnabled`
   defaulting to **false**. It is not a port type and gets no `PortType` member.
3. One nullable column on the soundcard settings row, plus the EF migration. Review the generated
   migration before applying it; if it proposes a drop, stop.
4. With the setting off, the emitted bit stream is byte-identical to M2's for the same packet.

**Write these tests first.** Append to `Fx25DecoderTests` and `AetherAprs.Tests/Modems/Fx25/Fx25EncoderTests.cs`

- `TransmitOff_ProducesTheSameBitsAsWithoutFx25` — compare the modulator input for the same packet,
  setting on versus off. This is the acceptance criterion, not a smoke test.
- `TransmitOn_WrapsWithTheTagForTheChosenBlockSize`.
- `AnExistingRowWithoutTheSetting_LoadsAsOff` — the migration's user-facing promise.

**Done when.** Three tests pass; the migration is reviewed; the default is off in the shipped build.

---

#### T-042 — KISS ports cannot reach FX.25

| | |
|---|---|
| Size | S |
| Depends on | T-041 |
| Closes | — |
| ADR | ADR-0014 |

**Files.** `AetherAprs/Factories/ModemFactory.cs`, new
`AetherAprs.Tests/Architecture/Fx25ExclusionTests.cs`

**Do exactly this.**

1. `ModemFactory.CreateKissModem` has no FX.25 dependency at all — the exclusion is structural, not an
   `if`. A KISS TNC owns framing; wrapping frames in the app would produce unreadable packets.
2. Document the exclusion in the ADR and in `README.md`. It is a documented limitation, not a bug.

**Write these tests first.** `Fx25ExclusionTests`

- `AKissModem_DoesNotReferenceFx25` — a source-text test over `Modems/Kiss/`: no `Fx25` symbol.

**Done when.** The test passes and the README states the exclusion once.

---

#### T-043 — Measure the improvement

| | |
|---|---|
| Size | M |
| Depends on | T-041 |
| Closes | — |
| ADR | ADR-0029 |

**Files.** `AetherAprs.Tests/Modems/Fx25/Fx25AcceptanceTests.cs`

**Do exactly this.**

1. `Fx25_DecodesAnAfaBurstThatPlainAx25Rejects` — same channel model as T-023, frame error rate
   measured with and without FX.25.
2. Record the equivalent SNR improvement in the commit body and in the ADR's Consequences section.

**Falsification.** If the measured improvement is under ~2 dB equivalent at 1200 baud, FX.25 transmit is
dropped from the shipped product and the receive path stays (interoperability is free). Record the
measurement either way.

**Done when.** The measurement is recorded, and either T-041 ships or its setting is removed.

---

#### T-044 — Close M3

| | |
|---|---|
| Size | S |
| Depends on | T-038 … T-043 |

Update `README.md`: the feature list gains "FX.25 forward error correction on receive, optional on
transmit (soundcard ports)". Update ADR-0013/0014 consequences with the measured number. Report the M3
gate.

**Done when.** `README.md` states FX.25 receive and the KISS exclusion once, the ADR consequences carry
the measured number, and the gate is in the commit body.

**M3 gate, recorded 2026-12-04.**

- Receive: FX.25 decode is always on, at the HDLC/AX.25 boundary (ADR-0013). It is transparent (a plain
  frame is tried first) and no setting can disable it.
- Transmit: **does not ship.** Measured at 8 dB SNR on the T-023 channel (3 kHz noise, ±40 Hz offset,
  ±0.5 % sample-rate error), plain AX.25 decodes 86 % (43/50) and FX.25 decodes 80 % (40/50) at best fit
  (2.4× airtime) or 52 % (26/50) with the shipped `Data191Check64` block (4.1× airtime). Equivalent SNR
  change ≈ **−1 dB**, under the +2 dB bar, so T-041's transmit encoder, setting, column and migration were
  reverted. Receive stays for interoperability and for the rare frame its parity can repair.
- KISS: structurally excluded from FX.25 (`Fx25ExclusionTests` scans `Modems/Kiss/`), because the TNC
  owns framing (ADR-0014).

---

