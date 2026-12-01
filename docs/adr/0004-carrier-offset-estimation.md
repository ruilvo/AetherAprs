<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0004: Carrier offset estimation and correction

## Status

Accepted — 2026-11-29

## Context

A receiver tuned a few tens of hertz off, or a transmitter whose audio tones are not exactly 1200 and
2200 Hz, presents the demodulator with shifted tones. `AfskDemodulator` correlates at exactly 1200 Hz
and 2200 Hz and has no notion of an offset. A 40 Hz error on 1200 Hz is a phase rotation of
2π·40/1200 ≈ 12° per bit, accumulating across a two-bit integration window — a measurable loss of
correlation magnitude, and at larger offsets a wrong decision.

Two distinct needs sit behind this:

1. **Correction**, so decoding works despite the offset. Needed in M1 at modest offsets (±40 Hz is
   common on 2 m) and essential in M4, where HF operators routinely sit ±100 Hz off and drift.
2. **Reporting**, so the operator can tune. A decoder that silently corrects an offset helps the
   packet and prevents the operator from fixing the station. HF operators need to know.

A third consideration: the offset is also the input to an operator-settable tuning shift. M4 lets the
operator move both tones to dodge QRM (`TuneOffsetHz`), which is a *deliberate* offset rather than an
error.

The two must not be confused. `TuneOffsetHz` is a configuration: the operator says "listen at
1600+Δ / 1800+Δ". The estimated carrier offset is a measurement: "the signal is Δ' away from where I
expected it".

## Decision

Estimate carrier offset in two stages, expose it, and apply it as a correction — while keeping the
operator's configured tuning shift separate from the measurement.

**Coarse stage (per frame, from the preamble).** During the opening HDLC flags, the demodulator
correlates the mark tone against a small bank of hypothesised offsets — for example ±0, ±25, ±50, ±75,
±100 Hz at 25 Hz spacing for AFSK profiles, and a narrower bank for HF where hunting is faster than the
operator can retune. The hypothesis with the largest integrated magnitude ratio wins. This gives an
initial estimate within half the bank spacing, before any payload bit is decided. The bank is a table
in the profile; it costs one correlator set per hypothesis over a few tens of bits, which is cheap and
happens once per frame.

**Fine stage (per frame, continuously).** A frequency-locked loop runs alongside the timing loop. Its
phase detector is the arctangent of the complex correlator output for the currently detected tone:
`θ = atan2(space_sin − mark_sin, space_cos − mark_cos)` adapted to the active tone. Because the tone
sequence is known once decided, the residual phase rotation per bit gives the frequency error
directly. A proportional-integral loop with a narrow bandwidth tracks it, which handles slow drift
(HF) without chasing noise.

**Applying the correction.** The estimator's output shifts the correlator's reference frequencies. Both
tones move together — the shift is a translation of the tone pair, not a change in spacing — because a
receiver offset moves the whole pair. The applied shift is `estimated_offset + TuneOffsetHz` for the
demodulator, and `TuneOffsetHz` alone for the modulator (the transmitter has no offset to correct; it
should transmit where the operator asked).

**Reporting.** `ModemStatistics` gains `CarrierOffsetHz` (the estimate, not including `TuneOffsetHz`)
and `TuningLocked`. A separate value reports the effective tone pair, so the UI can show
"1200/2200 Hz, offset +38 Hz, tuning shift −50 Hz" without the operator having to add anything up.

**Bounds.** The estimator refuses to report an offset beyond the profile's `MaxOffsetHz` and treats
lock outside it as failure rather than reporting a wild number. For Bell 202 the bound is roughly
±120 Hz (beyond which the tones overlap each other's band and the detector cannot separate them); for
HF, ±200 Hz.

## Alternatives considered

- **Correction only, no reporting.** Simpler and would decode packets. Rejected because an operator
  cannot then fix a mis-tuned station, and on HF an uncorrected offset is usually a symptom the
  operator wants to see.
- **Reporting only, no correction.** Honest to a fault: the operator must retune by hand to decode.
  Rejected — this is the behaviour that makes an app feel broken.
- **Estimate offset from the whole frame rather than per-bit.** More accurate for a static offset but
  cannot follow drift, and delivers no value until after the frame has already failed. Rejected for
  HF, where drift is the normal case.
- **Widen the correlator band instead of estimating.** Cheap, but widening the band admits more noise
  and does nothing for the phase rotation across the integration window. Rejected as treating the
  symptom.
- **A full AFC bank search on every bit.** Effective and wasteful; the coarse stage exists precisely so
  the fine stage does not need it.
- **Fold `TuneOffsetHz` into the estimate.** Rejected outright: conflating a configuration value with a
  measurement produces meaningless diagnostics and makes "why does it say I'm off frequency?" a
  permanent support question.

## Consequences

- Positive: decoding tolerates a mis-tuned receiver, which is the normal case in the field.
- Positive: the reported estimate is what the M4 tuning indicator renders (ADR-0016), so that UI needs
  no DSP of its own.
- Positive: slow drift on HF is tracked, which is a precondition for M4's usefulness.
- Negative: two loops (timing and frequency) interact. A frequency estimator that is too fast will
  fight the timing loop and produce jitter in both. Gains must be tuned together, and the acceptance
  test for drift (ADR-0015) is the check.
- Negative: the coarse bank costs a short per-frame overhead. Acceptable — it only runs during the
  preamble, and it is the difference between acquiring and not.
- Negative: an offset estimate from a noisy preamble can be wrong by a bank step, which is why the fine
  stage must be able to pull in at least half a bank step.
- Neutral: the existing `AfskModulator` needs a profile-level tuning shift so that transmit honours
  `TuneOffsetHz`. That is a small parameterisation, not new DSP.

## Revisit if

HF captures show the ±200 Hz bound and 25 Hz bank spacing are mismatched to real drift rates (either
too slow to acquire or too vague to be useful). Both are profile data, so the change is a table edit —
but it should follow a recorded measurement, not a hunch.
