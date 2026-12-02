<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Phase 1 — M1: Receiver robustness

[Back to the roadmap](../ROADMAP.md)

## Phase 1 — M1: Receiver robustness

**Goal.** Make the existing 1200-baud decoder work against a real radio, and remove every hardcoded
mode constant so that later modes are data.

**Why first.** Everything downstream inherits this. Building 300, 9600 and Icom on top of a decoder
that only round-trips its own modulator would produce four fragile features instead of one solid
one. It is also the cheapest milestone to verify, because the failure is measurable in isolation.

**Persisted change.** None. M1 is behaviour only; `AfskSettings` is untouched, so no migration.

---

#### T-015 — `ModemProfile` exists and carries typed quantities

| | |
|---|---|
| Size | S |
| Depends on | T-012 |
| Closes | T3-001 (remainder) |
| ADR | ADR-0007 |

**Files.** new `AetherAprs/Modems/ModemProfile.cs`, new `AetherAprs/Modems/ModemMode.cs`

**Do exactly this.**

1. `ModemMode` — enum with explicit values, one member per mode: `Bell202_1200 = 1`, `Hf300 = 2`,
   `G3Ruh_9600 = 3`. Values 2 and 3 are added by T-053 and T-061; add the members now with their
   descriptors so the profile is complete, and leave their detector registered but unused.
2. `ModemProfile` — `sealed record` with: `ModemMode Mode`, `BaudRate Baud`, `Hertz MarkFrequency`,
   `Hertz SpaceFrequency`, `Hertz Deviation`, `bool Scrambled`, `DetectorKind Detector`,
   `Hertz TuneOffset` (default `Hertz.Zero`).
3. `DetectorKind` — enum with explicit values: `Correlator = 1`, `Discriminator = 2`.
4. Static descriptor table `ModemProfiles.For(ModemMode)`, exhaustive with a throwing `default`.
   `Bell202_1200` = 1200 baud, 1200/2200 Hz, zero deviation, not scrambled, correlator.

**Write these tests first.** `AetherAprs.Tests/Modems/ModemProfileTests.cs`

- `EveryMode_HasADescriptor` — iterate `Enum.GetValues<ModemMode>()`; `For` must not throw.
- `EveryMode_HasAnExplicitNumericValue`.
- `Bell2021200_MatchesTheHistoricalConstants` — 1200 baud, 1200 Hz, 2200 Hz. This is the regression
  that proves the profile reproduces today's behaviour.

**Do not.** Do not put a `bool` parameter on `For`. Do not let a caller construct a `ModemProfile`
with values that contradict its descriptor — the table is the factory, the record's constructor is
`internal`.

**Done when.** Three tests pass; no production file references `AfskModulator.BaudRate` yet (T-016).

---

#### T-016 — The modulator and demodulator take a profile

| | |
|---|---|
| Size | M |
| Depends on | T-015 |
| Closes | — |
| ADR | ADR-0007 |

**Files.** `AetherAprs/Modems/Afsk/AfskModulator.cs`, `AetherAprs/Modems/Afsk/AfskDemodulator.cs`,
`AetherAprs/Modems/Afsk/AfskModem.cs`, `AetherAprs/Factories/ModemFactory.cs`

**Do exactly this.**

1. `AfskModulator` stops being `static`. It becomes `sealed class AfskModulator(ModemProfile profile)`
   with `Modulate(ReadOnlySpan<byte> bits, SampleRate sampleRate, double amplitude)`.
2. Delete the three `const`s (`MarkFrequencyHz`, `SpaceFrequencyHz`, `BaudRate`). Every reference reads
   `profile`.
3. `AfskDemodulator` takes the profile; `_samplesPerBit` derives from `profile.Baud` and the supplied
   `SampleRate`. The fixed grid itself stays — T-017 replaces it — but it must no longer read a static
   constant.
4. `AfskModem` resolves its profile from `AfskSettings` (which has no mode field yet, so always
   `Bell202_1200`) and passes it down.
5. `ModemFactory` constructs the profile-aware types. This is the only construction site (`A004`/`A005`).

**Write these tests first.** Rewrite `AetherAprs.Tests/Modems/Afsk/AfskDspTests.cs` around the
profile: every case gains a profile argument, and one new case
`ModulatingWithTheHistoricalProfile_ProducesTheHistoricalSamples` asserts the output is bit-identical
to a captured vector committed for this purpose.

**Do not.** Do not keep a parameterless overload "for tests". Pass the profile.

**Done when.** `grep -rn "AfskModulator.BaudRate\|MarkFrequencyHz" AetherAprs` returns only the
profile table; the DSP tests pass with the golden vector.

---

#### T-017 — Symbol timing recovery

| | |
|---|---|
| Size | L |
| Depends on | T-016 |
| Closes | — |
| ADR | ADR-0002 |

**Files.** new `AetherAprs/Modems/Afsk/SymbolTimingLoop.cs`, `AetherAprs/Modems/Afsk/AfskDemodulator.cs`

**Do exactly this.**

1. Implement a second-order digital PLL: phase error from the zero crossing of the filtered signal,
   loop filter with proportional and integral gains, sampling at the eye centre. Expose
   `TimingError` (a normalised ±0.5 fraction) as a property for the statistics snapshot (T-021).
2. Seed the loop from the first detected flag; declare lock when the timing error stays within ±0.1
   for eight consecutive bits.
3. Replace the fixed `_samplesPerBit` grid in `AfskDemodulator` with the loop's sample instants.
4. Keep the per-bit tone decision unchanged in this task; T-018 replaces the decision, not the timing.

**Write these tests first.** `AetherAprs.Tests/Modems/Afsk/SymbolTimingLoopTests.cs`

- `AOnePercentFastClock_IsTrackedWithinAFrame` — feed a symbol stream whose period is 0.99× nominal;
  assert the loop locks and the timing error converges below 0.1.
- `AZeroErrorClock_DoesNotWander` — 1000 symbols at nominal; timing error stays within ±0.02.
- `NoiseAlone_NeverLocks` — 1000 samples of noise; assert the loop does not declare lock.

**Do not.** Do not tune the gains to make `NoiseAlone_NeverLocks` pass by lowering the lock threshold
so far that a real signal never locks either. The two tests are the tension; satisfy both.

**Done when.** The three tests pass and the existing `AfskModemTests` decode cases still pass with the
loop in place.

---

#### T-018 — Band-pass pre-filter and correlator

| | |
|---|---|
| Size | L |
| Depends on | T-017 |
| Closes | — |
| ADR | ADR-0003 |

**Files.** new `AetherAprs/Modems/Afsk/ToneCorrelator.cs`,
new `AetherAprs/Modems/Afsk/BandPassFilter.cs`, `AetherAprs/Modems/Afsk/AfskDemodulator.cs`

**Do exactly this.**

1. `BandPassFilter` — a second-order biquad, centre at the profile's mean tone, width from the profile,
   coefficients computed once per profile and sample rate. `ReadOnlySpan<float>` in, out.
2. `ToneCorrelator` — for each symbol window, correlate against both tones with a window that tolerates
   a carrier offset up to the profile's tolerance. Return the decision plus a confidence.
3. `AfskDemodulator` uses filter → correlator → NRZI. Delete the per-bit DFT.
4. The correlator's window length becomes a profile-derived value, not a constant.

**Write these tests first.** `AetherAprs.Tests/Modems/Afsk/ToneCorrelatorTests.cs`

- `TonesAreSeparated_AtTheProfileFrequencies` — synthesise each tone, assert the correlator picks the
  right one with confidence above the threshold.
- `A40HzOffset_StillDecidesCorrectly` — the acceptance tolerance's inner bound.
- `ABandLimitedChannel_StillDecides` — pass both tones through the filter twice; decisions stay correct.
- `WhiteNoise_ProducesLowConfidence` — confidence must be below the decision threshold.

**Done when.** Four tests pass; the 1200-baud round trip in `AfskModemTests` still decodes.

---

#### T-019 — Carrier offset estimation

| | |
|---|---|
| Size | M |
| Depends on | T-018 |
| Closes | — |
| ADR | ADR-0004 |

**Files.** new `AetherAprs/Modems/Afsk/CarrierOffsetEstimator.cs`,
`AetherAprs/Modems/Afsk/AfskDemodulator.cs`, `AetherAprs/Modems/ModemStatistics.cs` (created in T-021)

**Do exactly this.**

1. Coarse: compare the energy in two adjacent bins around the expected mean tone. Fine: the phase
   rotation between successive symbol correlations.
2. Apply the estimate by shifting the correlator's reference frequencies. Expose `EstimatedOffset` as
   a `Hertz` on the demodulator and in the statistics snapshot.
3. In M1 this is DSP only; the operator-facing tuning UI arrives in M4 (T-057).

**Write these tests first.** `AetherAprs.Tests/Modems/Afsk/CarrierOffsetEstimatorTests.cs`

- `AKnownOffset_IsEstimatedWithinFiveHertz` — `[Theory]` over −40, −20, 0, +20, +40 Hz.
- `ADriftingOffset_IsTracked` — a linear drift of 10 Hz over 100 symbols; the estimate follows within
  10 Hz.

**Done when.** Both tests pass; `EstimatedOffset` appears in the statistics snapshot.

---

#### T-020 — The capability query

| | |
|---|---|
| Size | M |
| Depends on | T-015 |
| Closes | — |
| ADR | ADR-0005 |

**Files.** new `AetherAprs/Modems/ModemCapabilities.cs`, `AetherAprs/Modems/IAprsModem.cs`,
every `IAprsModem` implementation, `AetherAprs/Factories/ModemFactory.cs`

**Do exactly this.**

1. `ModemCapabilities` — `sealed record` with `IReadOnlyList<ModemMode> SupportedModes`,
   `SampleRate MinimumSampleRate`, `bool CanTransmit`, `bool CanKeyTransmitter`. No dictionary, no
   `object` (see `A021`/`A022`).
2. `IAprsModem` gains `ModemCapabilities Capabilities { get; }`.
3. Implement per modem: `AprsIsModem` supports no DSP modes and cannot key (it is a network link);
   `KissModem` reports the transport's capability, which is "no modes, cannot key" because the TNC
   owns the modem; `AfskModem` reports its profile's mode and its keyer's capability.
4. No UI change in this task. The settings page consumes it in T-042.

**Write these tests first.** `AetherAprs.Tests/Modems/ModemCapabilityTests.cs`

- `EveryModem_ReportsItsOwnMode` — a `[Theory]` over the three modem types.
- `NoModem_ClaimsAModeItCannotDecode` — assert `SupportedModes` is empty for KISS and APRS-IS.

**Done when.** Both tests pass; `ModemFactory` is still the only construction site.

---

#### T-021 — `ModemStatistics`

| | |
|---|---|
| Size | M |
| Depends on | T-017, T-019 |
| Closes | — |
| ADR | none |

**Files.** new `AetherAprs/Modems/ModemStatistics.cs`, `AetherAprs/Modems/Afsk/AfskModem.cs`,
`AetherAprs/Services/Ports/PortSessionManager.cs` (publish only), `AetherAprs/Services/Ports/IRuntimePortTelemetry.cs`

**Do exactly this.**

1. `ModemStatistics` — `sealed record` with: `long FramesDecoded`, `long FramesRejectedByFcs`,
   `Hertz EstimatedCarrierOffset`, `double TimingError`, `long DroppedSampleBlocks`,
   `SampleRate NegotiatedSampleRate`, `int ChannelCount`, `long Fx25CorrectedBytes` (zero until M3).
2. Publish it through the existing `IRuntimePortTelemetry`, which already carries connection progress.
   Do **not** add a second telemetry channel.
3. Surface it in the port detail page. One new section, five labelled rows, all localized.
4. Include it in the diagnostics export the support page already produces.

**Write these tests first.** `AetherAprs.Tests/Seams/ModemStatisticsSeamTests.cs`

- `Statistics_ArePublishedFromTheModemThatOwnsThem` — start a port with a scripted modem that reports
  two decoded frames; assert the telemetry projection reports exactly two.
- `AFailureToDecode_IsVisibleAsARejectionNotAsSilence` — a frame with a bad FCS increments
  `FramesRejectedByFcs` and leaves `FramesDecoded` unchanged.

**Done when.** Both tests pass; the port detail page shows the section in all eight languages.

---

#### T-022 — The channel-model test harness

| | |
|---|---|
| Size | M |
| Depends on | T-016 |
| Closes | — |
| ADR | ADR-0029 |

**Files.** new `AetherAprs.Tests/Modems/ChannelModel.cs`, `AetherAprs.Tests/Modems/SyntheticFrames.cs`

**Do exactly this.**

1. `ChannelModel` — `sealed class` with: `double SnrDb`, `Hertz CarrierOffset`, `double SampleRateError`,
   `double BandwidthHz`, `FadingModel Fading` (`None | TwoTap`). `Apply(ReadOnlySpan<float>)` returns
   the impaired signal, using a seeded `Random` so every run is reproducible.
2. `SyntheticFrames` — the golden bit patterns from ADR-0029, committed as byte arrays with a comment
   naming their source (synthesised, not captured).
3. No assertions in this task; it is the instrument. T-023 makes the measurements.

**Write these tests first.** `AetherAprs.Tests/Modems/ChannelModelTests.cs`

- `TheSameSeed_ProducesTheSameSignal` — determinism is what makes every measurement below repeatable.
- `HigherSnr_ProducesLowerError` — a monotonicity sanity check on the instrument itself.

**Done when.** Both tests pass and the harness is used by at least one test.

---

#### T-023 — The acceptance measurements

| | |
|---|---|
| Size | M |
| Depends on | T-022 |
| Closes | — |
| ADR | ADR-0029 |

**Files.** new `AetherAprs.Tests/Modems/AfskAcceptanceTests.cs`

**Do exactly this.** Write the four acceptance criteria as tests, with the numbers from this roadmap
literally in the assertions:

1. `TenDbSnr_DecodesNinetyFivePercent` — 200-frame bursts, 3 kHz noise bandwidth, offset uniformly in
   ±40 Hz, sample-rate error ±0.5%. Assert `decoded >= 190`.
2. `EightDbSnr_DecodesEightyPercent` — the same impairments. Assert `decoded >= 160`.
3. `TenThousandNoiseBursts_ProduceNoFrameWithAValidFcs` — assert exactly zero.
4. `InjectedOffset_IsReportedWithinFiveHertzRms` — RMS over 50 bursts at 20 dB SNR.

**Amended by measurement.** This task was first specified at 6 dB SNR for the second criterion. The
measurement says that is not a property any noncoherent detector has: at 6 dB in 3 kHz and 1200 baud the
`Eb/N0` is 9.98 dB, the noncoherent bound is a bit-error rate of 3.4 × 10^-3, and a 140-bit frame therefore
survives 62 % of the time. The receiver decoded 75/200 (38 %), an ideal noncoherent reference decoder with
perfect timing decoded 101/200 (51 %), and the receiver first reaches 80 % at 8 dB (178/200, 89 %). The
criterion and the roadmap's §9.2 row were moved to 8 dB rather than the receiver being tuned to a number no
receiver of this kind can reach; closing the ~2 dB between the measurement and the noncoherent bound is the
follow-up at the end of this file. The offset row was likewise pinned to the SNR it is measured at: at 20 dB
the estimate is 5.05 Hz RMS from a single frame and 3.6 Hz from a burst of five, so the criterion measures a
burst of five frames, which is what a tracker needs to settle.

**Do not.** Do not lower a threshold to make a test pass. If a threshold cannot be met, that is the
falsification condition — stop and report (see §1.4).

**Done when.** All four pass, and the measured numbers are recorded in the commit body.

---

#### T-024 — Rewrite the existing DSP tests around the profile

| | |
|---|---|
| Size | M |
| Depends on | T-016 … T-023 |
| Closes | — |
| ADR | none |

**Files.** `AetherAprs.Tests/Modems/Afsk/AfskDspTests.cs`, `AetherAprs.Tests/Modems/Afsk/AfskModemTests.cs`

**Do exactly this.**

1. Every case gains a `ModemProfile`. `Bell202_1200` is the default so the diff stays small.
2. Delete cases that asserted implementation details of the fixed grid (they no longer exist).
3. `HdlcFramerTests` and `TxTimingTests` are untouched and must stay green — they are the proof the
   framing and timing layers did not move.

**Done when.** Both files pass; the total test count has risen because T-017–T-023 added tests and
nothing was deleted except grid-specific assertions, which the commit body lists one by one.

---

#### T-025 — No mode constant survives in the modem

| | |
|---|---|
| Size | S |
| Depends on | T-016 |
| Closes | — |
| ADR | ADR-0007 |

**Files.** new `AetherAprs.Tests/Architecture/ModemConstantTests.cs`

**Do exactly this.**

1. A source-text test in the `SourceScanner` style: no file under `AetherAprs/Modems/` may contain
   `1200`, `2200`, `1600`, `1800` or `9600` as a numeric literal. The only allowed home is
   `ModemProfile`'s descriptor table.
2. Write it before T-016 and watch it fail.

**Done when.** The test passes, and it fails if any mode literal is reintroduced anywhere in `Modems/`.

---

#### T-026 — Document the receiver

| | |
|---|---|
| Size | S |
| Depends on | T-023 |
| Closes | — |
| ADR | ADR-0002 … ADR-0005 |

**Files.** `README.md`

**Do exactly this.** The AFSK row of the ports table gains "adaptive timing and carrier recovery". The
feature list names the measured floor (the three numbers from T-023). Do not promise anything the
tests do not assert.

**Done when.** `README.md` states only measured facts.

---

#### T-027 — Close M1

| | |
|---|---|
| Size | S |
| Depends on | T-015 … T-026 |
| Closes | — |
| ADR | none |

**Do exactly this.**

1. Run the full suite; confirm every M1 acceptance test passes.
2. Update each ADR-0002…0005 "Consequences" section with the measured numbers, as ADR-0030 requires.
3. Update the ledger: every Phase 0 row that named M1 as a dependency gets its status confirmed.
4. Report the M1 gate: tests, warnings, measured SNR values, and whether the falsification condition
   was met.

**Done when.** The M1 acceptance criteria in §9.2 are all measured and recorded.

---

#### Follow-up — Close the receiver's implementation loss

| | |
|---|---|
| Size | M |
| Depends on | T-023 |
| Closes | `M1-001` in `docs/audits/deslop-ledger.md` |
| ADR | a new ADR if the detector's shape changes |

Deliberately outside the T-001 … T-121 numbering: the numbering is append-only, and this is an
improvement to a milestone that already meets its bar. It is a goal, not a defect.

**What the measurement says.** T-023 decodes 38 % of frames at 6 dB SNR, where an ideal noncoherent
detector with perfect timing decodes 51 % and the noncoherent bound is 62 %. Two measured causes account
for most of the difference:

1. The band-pass filter's equivalent noise bandwidth is **1906 Hz** against a 1600 Hz pass band (measured
   by feeding it white noise and comparing input and output power), worth about 0.8 dB.
2. The correlator integrates over a two-bit Hann window while deciding every bit, which gives away about
   1.3 dB against the single-bit perfect-timing reference decoder.

**Do exactly this, in this order, stopping when the reason to continue is measured rather than hoped.**

1. Steepen the band-pass: more biquad sections or an FIR of the same pass band, then re-measure the
   equivalent noise bandwidth and T-023's two SNR criteria.
2. Replace the two-bit correlator window with a detector that integrates over the decided symbol, keeping
   the DPLL and the carrier-offset shift. Measure against the reference decoder at 6 dB.
3. Widen the offset estimator's median window from 9 to 15 and re-run
   `InjectedOffset_IsReportedWithinFiveHertzRms`; T-019 measured 0.10 Hz static error and 3.5 Hz drift at
   that width against the 10 Hz drift requirement.

**Do not.** Do not move T-023's thresholds again. They now sit at measured capability; this follow-up
exists to raise the capability, not to restate the bar. A coherent detector is the only route to 80 % at
6 dB and would be its own decision with its own ADR.

**Done when.** The receiver is within 0.5 dB of the noncoherent bound at 6 dB, the residual is named, and
`M1-001` is closed with the measurement.

---

## Phase 2 — M2: Soundcard mode model and per-port audio
