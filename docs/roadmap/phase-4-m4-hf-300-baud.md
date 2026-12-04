<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Phase 4 — M4: 300 baud HF and the tuning indicator

[Back to the roadmap](../ROADMAP.md)

**Goal.** A working HF path: 300 baud, 1600/1800 Hz, operator-adjustable tuning, with a tuning indicator
good enough to align a receiver by ear and by eye.

**Why fourth.** HF is where APRS on a phone actually matters — long-range, low power, no infrastructure.
It is also the milestone that forces the AFC work to be usable rather than merely present.

**Persisted change.** None beyond `TuneOffsetHz` already added in M2 (T-034).

**Depends on.** T-019 (the offset estimate exists), T-034 (the mode field and the offset field exist).

---

#### T-045 — The HF profile row

| | |
|---|---|
| Size | S |
| Depends on | T-015 |
| Closes | — |
| ADR | ADR-0015 |

**Files.** `AetherAprs/Modems/ModemProfile.cs`

**Do exactly this.**

1. Complete the `Hf300` descriptor that T-015 created as a placeholder: 300 baud, 1600 Hz mark, 1800 Hz
   space, 200 Hz shift, not scrambled, `DetectorKind.Discriminator`.
2. The modulation index is ≈ 0.67 — below the point where one bit of integration can separate the
   tones. Record that number in the descriptor's doc comment, because it is *why* the detector differs.

**Write these tests first.** Append to `ModemProfileTests`

- `Hf300_MatchesTheAdrNumbers` — 300, 1600, 1800, 200.
- `Hf300_UsesTheDiscriminatorNotTheCorrelator` — the one assertion that stops a future "simplification".

**Done when.** Both tests pass.

---

#### T-046 — The discriminator detector

| | |
|---|---|
| Size | L |
| Depends on | T-045 |
| Closes | — |
| ADR | ADR-0015 |

**Files.** new `AetherAprs/Modems/Afsk/DiscriminatorDetector.cs`, `AetherAprs/Modems/Afsk/AfskDemodulator.cs`

**Do exactly this.**

1. `DiscriminatorDetector` — instantaneous frequency estimate from the phase difference of successive
   samples, then multi-bit integration over the symbol, then a decision at the eye centre supplied by
   `SymbolTimingLoop`.
2. `AfskDemodulator` selects the detector from `profile.Detector` through an exhaustive switch with a
   throwing `default`. No `if (isHf)`.
3. The correlator path stays intact for Bell 202.

**Write these tests first.** `AetherAprs.Tests/Modems/Afsk/DiscriminatorDetectorTests.cs`

- `TheTwoHfTones_AreSeparatedAtThreeHundredBaud` — the case a per-bit DFT cannot do.
- `WhiteNoise_ProducesNoDecisionsAboveThreshold`.
- `EveryDetectorKind_IsReachable` — an exhaustive-switch guard: iterate `DetectorKind`, assert the
  demodulator accepts each.

**Do not.** Do not delete the correlator. Bell 202 keeps it until a measurement says otherwise.

**Done when.** Three tests pass and Bell 202's acceptance tests from T-023 still pass.

---

#### T-047 — The operator tuning offset

| | |
|---|---|
| Size | M |
| Depends on | T-046 |
| Closes | — |
| ADR | ADR-0004, ADR-0015 |

**Files.** `AetherAprs/Modems/Afsk/AfskModem.cs`, `AetherAprs/Configuration/SoundcardSettings.cs`

**Do exactly this.**

1. `profile.TuneOffset` shifts both tones on receive and on transmit. One value, applied once, in the
   profile the modem resolved — not read separately by the modulator and the demodulator.
2. The estimate from T-019 is independent of the operator offset: the statistics report the *residual*
   offset after the operator's manual correction, because that is the number the operator is tuning.

**Write these tests first.** `AetherAprs.Tests/Seams/TuneOffsetSeamTests.cs`

- `TransmitAndReceiveUseTheSameTonePair` — a locally transmitted frame decoded by the same port at a
  zero residual returns a bit-identical payload.
- `AManualOffset_MovesBothTonesEqually` — assert on the modulator's output frequency content, not on a
  field.

**Done when.** Both tests pass.

---

#### T-048 — The tuning indicator

| | |
|---|---|
| Size | M |
| Depends on | T-047 |
| Closes | — |
| ADR | ADR-0016 |

**Files.** new `AetherAprs/ViewModels/Components/TuningIndicatorViewModel.cs`, new
`AetherAprs/Views/Components/TuningIndicatorComponent.axaml` (+ `.axaml.cs`),
`AetherAprs/ViewLocator.cs`, `AetherAprs/Views/Pages/AddEditPortPage.axaml`

**Do exactly this.**

1. A numeric `TuneOffsetHz` readout and a two-axis mark/space indicator. Deliberately **not** a
   waterfall (ADR-0016).
2. The view model reads `ModemStatistics` through the existing `IRuntimePortTelemetry` projection. It
   subscribes to no Avalonia type (the `DependencyDirectionTests` rule applies).
3. Register the view in `ViewLocator`'s explicit switch. A missing entry renders the placeholder text,
   so this step is easy to forget and obvious when forgotten.
4. All labels are `{loc:Loc Key}`; the new keys land in `Strings.resx` and all seven translations.

**Write these tests first.** `AetherAprs.Tests/ViewModels/Components/TuningIndicatorViewModelTests.cs`

- `AnOffsetFromTheTelemetry_IsShownWithoutRoundingError` — 10 Hz in, 10 Hz shown.
- `NoSession_ShowsZeroAndIsDisabled` — never a stale value from the previous session.
- `ViewLocatorResolvesTheComponent` — `ViewLocatorRoutingTests` style.

**Do not.** Do not put DSP code in the view model. It renders a number it was given.

**Done when.** Three tests pass; the component renders in the port editor for HF modes only.

---

#### T-049 — HF channel tests

| | |
|---|---|
| Size | M |
| Depends on | T-046 |
| Closes | — |
| ADR | ADR-0029 |

**Files.** `AetherAprs.Tests/Modems/Afsk/HfAcceptanceTests.cs`

**Do exactly this.** The acceptance criteria as tests, with the numbers literally in the assertions:

1. `ThreeHundredBaud_DecodesNinetyPercentAtTenDbWithDrift` — 100-frame bursts, ±60 Hz offset plus slow
   drift. Assert `decoded >= 90`.
2. `NumericOffset_MatchesTheInjectedOffsetWithinTenHertz`.
3. `Fading_TwoTapModel_StillDecodesAboveEightyPercent` — the impairment the roadmap names explicitly.

**Do not.** Do not claim off-air performance. The test is a defined channel model; §9.4 of the roadmap
says so.

**Done when.** All three pass and the numbers are in the commit body.

---

#### T-050 — Prove the 1200-baud path did not regress

| | |
|---|---|
| Size | S |
| Depends on | T-046 |
| Closes | — |
| ADR | ADR-0015 |

**Files.** `AetherAprs.Tests/Modems/Afsk/AfskAcceptanceTests.cs`

**Do exactly this.** Re-run T-023's four tests with the discriminator detector present in the codebase.
They must pass unchanged. If they do not, the detector selection leaked into the Bell 202 path — fix the
selection, not the threshold.

**Done when.** T-023's tests pass with no edit to them.

---

#### T-051 — Record the falsification outcome

| | |
|---|---|
| Size | S |
| Depends on | T-049, T-050 |
| Closes | — |
| ADR | ADR-0015 |

**Do exactly this.** Update ADR-0015's Consequences with the measured result and state explicitly
whether the falsification condition was met. If the discriminator failed the HF criteria but the
correlator passed, the HF mode ships on the correlator with a narrower documented offset tolerance — a
recorded decision, not a silent fallback.

---

#### T-052 — Close M4

| | |
|---|---|
| Size | S |
| Depends on | T-045 … T-051 |

`README.md`: the ports table gains an HF row; the feature list names 300 baud; the requirements section
notes HF needs an SSB transceiver and a means to get its audio in and out. Report the M4 gate.

**M4 gate, recorded 2026-12-05.**

- HF mode: 300 baud on 1600/1800 Hz, operator-adjustable tuning offset applied to both tones on receive
  and transmit, and a numeric + two-axis tuning indicator on the port editor for HF.
- Detector: **the correlator, not the discriminator.** T-046's frequency discriminator decodes nothing at
  300 baud on the shared timing loop (0/100 at 10 dB); its eye is correct but the loop slips a whole bit
  under noise. The correlator on the same tone pair meets the bar. Recorded in ADR-0015's Consequences
  (T-051); the discriminator stays in the tree, tested and selectable.
- Measured at 10 dB SNR, 3 kHz noise, ±40 Hz offset, ±0.3 % clock error, 100-frame bursts:
  **98/100 decoded plain, 93/100 through two-tap fading.** Offset estimate within **1.13 Hz worst,
  0.39 Hz RMS.** The documented HF tuning window is **±40 Hz**: at ±60 Hz the correlator drops to 65 %,
  because a 200 Hz shift inside a two-bit window overlaps the tones. The indicator exists to get inside it.
- 1200 baud unchanged: T-023's four acceptance tests and its 5 Hz RMS offset bound pass with Bell 202 still
  on the correlator.
- These are defined-channel-model numbers, not off-air performance (ADR-0029).
