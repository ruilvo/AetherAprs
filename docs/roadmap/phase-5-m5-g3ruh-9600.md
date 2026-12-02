<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Phase 5 — M5: 9600 baud G3RUH

[Back to the roadmap](../ROADMAP.md)

**Goal.** A real 9600-baud software modem: scrambled baseband FSK, no AFSK, working wherever the audio
path is wide enough.

**Why fifth.** It needs M1's timing recovery and M2's per-port audio, and it is the mode most likely to
be limited by hardware rather than software — so it goes after the modes that are certain to work.

**Persisted change.** None. The mode is a `ModemMode` member and a profile row.

**Depends on.** T-017 (timing recovery), T-029 (per-port audio with a negotiated sample rate), T-031
(the ring has a drop counter), T-045 (a second non-correlator detector exists, so the pattern is known).

---

#### T-053 — The G3RUH scrambler

| | |
|---|---|
| Size | M |
| Depends on | T-015 |
| Closes | — |
| ADR | ADR-0018 |

**Files.** new `AetherAprs/Modems/G3ruh/G3RuhScrambler.cs`, new `AetherAprs/Modems/G3ruh/G3RuhDescrambler.cs`

**Do exactly this.**

1. Polynomial `x^17 + x^12 + 1`, self-synchronising, applied **before** NRZI on transmit and removed
   **after** NRZI on receive.
2. Two types, not one type with a `bool encode` parameter — a boolean that selects behaviour is two
   methods (`T10`).
3. Both expose `Reset()` so a new session starts from a known state; a stale shift register across a
   reconnect would corrupt the first frame.

**Write these tests first.** `AetherAprs.Tests/Modems/G3ruh/ScramblerTests.cs`

- `RoundTrip_IsBitExactForTenMegabytes` — seeded pseudo-random, chunked so the test does not allocate
  10 MB at once.
- `AnArbitraryMidStreamStart_ConvergesWithinOneFrame` — start the descrambler at each of 17 bit offsets;
  every one converges inside one flag.
- `Reset_ClearsTheShiftRegister` — scrambling the same input after reset gives the same output.

**Done when.** Three tests pass.

---

#### T-054 — The baseband modulator

| | |
|---|---|
| Size | M |
| Depends on | T-053 |
| Closes | — |
| ADR | ADR-0018 |

**Files.** new `AetherAprs/Modems/G3ruh/BasebandFskModulator.cs`

**Do exactly this.**

1. Baseband FSK at ±4800 Hz deviation, no mark/space tone pair. The scrambler runs first.
2. A pulse-shaping filter on the symbol edges — G3RUH's spectrum depends on it, and a square wave at
   9600 baud through a 48 kHz path is not the signal the mode specifies.
3. The modulator is selected from `profile.Mode`, not from a flag on `AfskModulator`. G3RUH is not AFSK.

**Write these tests first.** `AetherAprs.Tests/Modems/G3ruh/BasebandModulatorTests.cs`

- `TheSpectrumIsCentredOnBaseband` — assert the mean of the instantaneous frequency is ≈ 0.
- `AMarkAndASpace_AreSymmetricAboutZero` — ±4800 Hz within tolerance.
- `TheOutputIsBounded` — no sample exceeds ±1.0, so a later stage cannot clip invisibly.

**Done when.** Three tests pass.

---

#### T-055 — The baseband demodulator

| | |
|---|---|
| Size | L |
| Depends on | T-054, T-017 |
| Closes | — |
| ADR | ADR-0018 |

**Files.** new `AetherAprs/Modems/G3ruh/BasebandFskDemodulator.cs`,
new `AetherAprs/Modems/G3ruh/MatchedFilter.cs`

**Do exactly this.**

1. Matched filter matched to the modulator's pulse shape, then a frequency discriminator, then the
   shared `SymbolTimingLoop`.
2. The descrambler runs after NRZI decode.
3. The discriminator output is exposed as a normalised confidence for the statistics snapshot (T-058).

**Write these tests first.** `AetherAprs.Tests/Modems/G3ruh/BasebandDemodulatorTests.cs`

- `LoopbackAtFortyEightThousand_DecodesCleanly` — modulator straight into demodulator, no impairment.
- `LoopbackAtFortyFourOneHundred_DecodesCleanly` — the production rate.
- `WhiteNoise_ProducesLowConfidenceDecisions`.

**Done when.** Three tests pass.

---

#### T-056 — The slicer and NRZI for baseband

| | |
|---|---|
| Size | S |
| Depends on | T-055 |
| Closes | — |
| ADR | ADR-0018 |

**Files.** new `AetherAprs/Modems/G3ruh/Slicer.cs`, `AetherAprs/Modems/G3ruh/BasebandFskDemodulator.cs`

**Do exactly this.**

1. `Slicer` turns the discriminator's continuous output into bits at the symbol instants: a decision
   threshold, an adaptive reference and a hysteresis band so noise near the threshold does not chatter.
2. The existing HDLC deframer consumes the bits unchanged. This is the whole point of the plan: framing
   does not know which modem produced the bits.

**Write these tests first.** `AetherAprs.Tests/Modems/G3ruh/SlicerTests.cs`

- `ACleanSignal_ProducesTheExactBitSequence`.
- `AnAmplitudeStep_DoesNotProduceABurstOfErrors` — an adaptive reference must absorb it.
- `HdlcDeframer_ConsumesTheSlicerOutputUnchanged` — a seam test between two real types.

**Done when.** Three tests pass and `HdlcFramerTests` is untouched.

---

#### T-057 — The sample-rate floor

| | |
|---|---|
| Size | S |
| Depends on | T-029 |
| Closes | — |
| ADR | ADR-0017, ADR-0019 |

**Files.** `AetherAprs/Configuration/SoundcardSettings.cs`, new
`AetherAprs/Services/Audio/MinimumSampleRateGate.cs`,
`AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs`

**Do exactly this.**

1. `MinimumSampleRateGate.Evaluate(ModemProfile, SampleRate)` returns a domain result:
   `Allowed` or `TooLow(SampleRate required, SampleRate reported)`. Not a `bool`, not an exception.
2. A port whose profile is `G3Ruh_9600` cannot be **saved** on a device reporting below the profile's
   floor, and the settings page explains why instead of silently reverting.
3. This is the only hard gate the app applies. Everything else is "declare, do not probe" (ADR-0019):
   the mode is offered on any device at or above the floor, with a localized note that the audio path
   decides whether the signal actually survives.

**Write these tests first.** `AetherAprs.Tests/Services/Audio/MinimumSampleRateGateTests.cs`

- `BelowTheFloor_IsRefusedWithBothRates` — the message names the required and reported rates.
- `AtTheFloor_IsAllowed` — "minimum" is inclusive; an off-by-one here refuses a valid device.
- `EveryMode_HasAFloor` — iterate `ModemMode`; no profile answers zero.

**Done when.** Three tests pass; the refusal path is localized in all eight languages.

---

#### T-058 — Statistics that make a failed 9600 attempt diagnosable

| | |
|---|---|
| Size | S |
| Depends on | T-055, T-021 |
| Closes | — |
| ADR | ADR-0019 |

**Files.** `AetherAprs/Modems/ModemStatistics.cs`, `AetherAprs/Modems/G3ruh/BasebandFskDemodulator.cs`

**Do exactly this.**

1. `ModemStatistics` already carries `DroppedSampleBlocks`, `NegotiatedSampleRate` and `ChannelCount`
   from T-021. Add `double SymbolConfidence` (the mean of the slicer's confidence over the last N
   symbols) — it is the number that tells an operator "the audio path is not wide enough".
2. Surface it beside `EstimatedCarrierOffset` in the port detail page.

**Write these tests first.** Append to `ModemStatisticsSeamTests`

- `ALowConfidenceSignal_IsVisibleAsLowConfidenceNotAsSilence`.

**Done when.** The test passes and the value appears in the diagnostics export.

---

#### T-059 — Loopback acceptance

| | |
|---|---|
| Size | M |
| Depends on | T-055 |
| Closes | — |
| ADR | ADR-0018 |

**Files.** `AetherAprs.Tests/Modems/G3ruh/G3ruhAcceptanceTests.cs`

**Do exactly this.** The acceptance criteria as tests:

1. `LoopbackAtFortyFourOneHundred_DecodesNinetyFivePercentAtFifteenDb` — 200-frame bursts.
2. `LoopbackAtFortyEightThousand_DecodesNinetyFivePercentAtFifteenDb`.
3. `TenMegabytesOfScrambledData_RoundTripIsBitExact` — the scrambler criterion, end to end.

**Done when.** All three pass with the numbers in the commit body.

**Falsification.** If loopback at 44100 Hz cannot meet acceptance, the sample-rate floor is wrong or the
implementation is wrong — that is a bug, not a scope question, and the phase does not close until it is
resolved.

---

#### T-060 — The honest-failure test

| | |
|---|---|
| Size | S |
| Depends on | T-059 |
| Closes | — |
| ADR | ADR-0019 |

**Files.** append to `G3ruhAcceptanceTests`

**Do exactly this.**

1. `AThreeToThreeThousandHertzVoicePath_FailsVisibly` — band-limit the channel to 300–3000 Hz (what a
   phone speaker/microphone, and probably network audio, actually provides). Assert frame error rate
   above 90%, **and** that no false frame with a valid FCS is emitted, **and** that the statistics show
   the failure.
2. This is a test, not a warning label. The app does not pretend the mode works on a voice path.

**Done when.** The test passes and `README.md` states the wideband requirement plainly, not in a
footnote.

---

#### T-061 — Close M5

| | |
|---|---|
| Size | S |
| Depends on | T-053 … T-060 |

`README.md`: the ports table gains a 9600 row with the wideband caveat spelled out. Record the M5 gate
and the measured numbers in ADR-0018's Consequences.
