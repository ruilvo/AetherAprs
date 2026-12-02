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

**Edit made while implementing this decision (T-019).** The coarse stage below is written as a
hypothesis bank. It was not built, because the fine stage turned out to acquire on its own: the phase
rotation between two symbols is unambiguous up to `sampleRate / (2 · symbolPeriod)`, which at 1200 baud
and 48 kHz is ±600 Hz, five times the ±120 Hz a Bell 202 profile bounds. A bank would disambiguate a
range the rotation cannot reach, and it would cost a correlator set per hypothesis per frame for a
result the first fine measurement already gives. The Decision's coarse paragraph, one Alternatives bullet
and three Consequence bullets were rewritten to describe what was built; the bank survives in the
Decision as the fallback for a profile whose bound ever exceeds its rotation range.

## Decision

Estimate carrier offset in two stages, expose it, and apply it as a correction — while keeping the
operator's configured tuning shift separate from the measurement.

**Acquisition (per frame, from the opening flags).** The first measurements of the opening HDLC flags
are themselves the acquisition, because the phase rotation between two symbols is unambiguous over a
range five times the bound (see the Context edit above). A measurement is taken only from the interior
of a run of the same tone: the correlator integrates over two symbols and reads the result half a symbol
late, so the first and last symbol of a run each have a window that reaches across a tone change. The
interior reads the carrier to a fraction of a hertz; the edges read it tens of hertz wrong, and that is
this estimator's whole error budget. The estimate is reported as locked once `LockObservations`
measurements agree. A profile whose `MaxOffsetHz` ever exceeds the rotation range needs a hypothesis
bank — for example ±0, ±25, ±50, ±75, ±100 Hz at 25 Hz spacing — and that table is where it goes.

**Fine stage (per frame, continuously).** The same measurement keeps running: the phase of the complex
correlator output for the decided tone, differenced against the previous symbol carrying the same tone,
minus the rotation the reference frequency accounts for. The residual per symbol gives the frequency
error directly, with no loop filter of its own — the estimator's running median is the loop, and its
narrowness is what keeps it from chasing noise or fighting the timing loop. Because the estimate is fed
back into the correlator's references (below), the quantity being tracked is the residual error, so a
station that drifts is followed rather than merely observed.

**Applying the correction.** The estimator's output shifts the correlator's reference frequencies. Both
tones move together — the shift is a translation of the tone pair, not a change in spacing — because a
receiver offset moves the whole pair. The applied shift is `estimated_offset + TuneOffsetHz` for the
demodulator, and `TuneOffsetHz` alone for the modulator (the transmitter has no offset to correct; it
should transmit where the operator asked).

**Reporting.** `ModemStatistics` gains `CarrierOffsetHz` (the estimate, not including `TuneOffsetHz`)
and `TuningLocked`. A separate value reports the effective tone pair, so the UI can show
"1200/2200 Hz, offset +38 Hz, tuning shift −50 Hz" without the operator having to add anything up.

**Bounds.** The estimator refuses to report an offset beyond a bound derived from the profile's lower
tone — ten per cent of it, which is 120 Hz for Bell 202's 1200 Hz mark and 160 Hz for HF's 1600 Hz — and
treats lock outside it as failure rather than reporting a wild number. That is the point where the
tones' pass bands start to overlap and the detector can no longer separate them, so it is the widest
offset a measurement from this receiver means anything. Deriving it from the pair rather than storing a
`MaxOffsetHz` per profile means a new profile inherits a sensible bound instead of a field to fill in.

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
- **A full AFC bank search on every bit.** Effective and wasteful: the phase rotation between two
  symbols already names the offset over a range wider than any profile bounds, so a bank here would
  search a space the estimator cannot occupy.
- **Fold `TuneOffsetHz` into the estimate.** Rejected outright: conflating a configuration value with a
  measurement produces meaningless diagnostics and makes "why does it say I'm off frequency?" a
  permanent support question.

## Consequences

- Positive: decoding tolerates a mis-tuned receiver, which is the normal case in the field.
- Positive: the reported estimate is what the M4 tuning indicator renders (ADR-0016), so that UI needs
  no DSP of its own.
- Positive: slow drift on HF is tracked, which is a precondition for M4's usefulness.
- Positive: the estimate is accurate to a fraction of a hertz once the flags are through — measured
  across 20 seeds × 5 offsets at ±40 Hz, the worst static error was 0.17 Hz, and a 10 Hz ramp over 100
  symbols was followed to within 3.2 Hz. The acceptance thresholds are 5 Hz and 10 Hz.
- Negative: the estimator and the timing loop observe each other. A shift of the correlator's
  references moves the soft value the timing loop steers by, so the correction is applied only when the
  estimate has moved a whole `ShiftThresholdHertz` and the measurement ignores the symbols on either
  side of that shift. Gains do not need tuning together, but the shift threshold and the run gate do.
- Negative: measurements exist only inside a run of equal tones, and the run must be long enough that
  the correlator's two-symbol window sits wholly within it. In random APRS data a run of four is common
  but not guaranteed, so a frame of alternating bits yields few measurements and a short burst may
  never lock. That is acceptable for reporting; the decoding does not depend on the estimate.
- Neutral: the existing `AfskModulator` needs a profile-level tuning shift so that transmit honours
  `TuneOffsetHz`. That is a small parameterisation, not new DSP.
- Measured end to end at M1 close (T-027), through the whole receiver rather than the estimator alone:
  the reported offset is within 5.05 Hz RMS over 50 single-frame bursts at 20 dB SNR, and within
  3.64 Hz RMS when a burst's five frames are combined; at 10 dB it is 12.77 Hz. The acceptance criterion
  is 5 Hz RMS at 20 dB. The residual at 20 dB is measurement noise from the run gate, not an
  uncorrected offset — the 10 dB decode rate of 198 of 200 frames shows the correction is doing its
  job, and widening the median from 9 to 15 changed the RMS not at all because a short burst yields too
  few usable measurements to fill the window.

## Revisit if

HF captures show drift faster than the nine-measurement median window follows, or a profile's
`MaxOffsetHz` grows beyond `sampleRate / (2 · symbolPeriod)` so that the phase rotation can no longer
resolve it. Both are profile data and estimator constants, so the change is a table edit — but it
should follow a recorded measurement, not a hunch, and the first response to faster drift is a shorter
window, not a hypothesis bank.
