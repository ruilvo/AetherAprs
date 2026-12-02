<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0029: Synthetic golden vectors now, off-air corpus later

## Status

Accepted — 2026-11-29

## Context

Every decoder in this roadmap is verified against a channel model: synthesised frames, additive noise, a
carrier offset, a sample-rate error, optional fading or band-limiting. That is the right foundation — it is
deterministic, fast, runs in CI, and lets a regression be attributed to a specific change.

It is also insufficient in one specific way that matters here: **the synthetic channel is a model, and real
radio links are not.** A decoder can pass every synthetic test and fail on real audio because of something
the model does not represent — a receiver's IF filter shape, a radio's ALC pumping during TX delay, a
speaker's nonlinearity, an Android audio effect nobody knew was attached. The roadmap's most likely
disappointment is exactly this: a milestone that is green in CI and marginal in the field.

The obvious remedy is a corpus of real off-air captures: WAV files of actual APRS transmissions at known
modes, committed as test assets. That is the gold standard and it is what mature soundmodem projects have.

Three things stop it being the *starting* point:

1. **Provenance.** An off-air capture contains another operator's transmission. Committing it requires both a
   licence (REUSE demands an SPDX declaration per file) and a record of where it came from. "Found in a
   forum" is not a provenance.
2. **Availability.** There is no capture yet. The author has no corpus in hand, and M1's whole point is to
   create decoders good enough that real captures become worth collecting.
3. **Interpretability.** Without known ground truth (what was transmitted, at what SNR, with what offset), a
   real capture proves only that a frame decoded — useful, but not a measurement.

*Edit made while implementing this decision (T-022):* the channel model now exists as
`AetherAprs.Tests/Modems/ChannelModel.cs` with `SyntheticFrames.cs` beside it. Two details of the model
worth recording, because they are easy to get wrong: the carrier offset is applied to the **analytic**
signal (the signal plus its Hilbert transform), not by multiplying with a cosine — a real signal multiplied
by a cosine carries the tone at both the shifted frequency and its mirror, which measures a two-tone channel
rather than an offset; and the analysis reads the signal as silence past its end instead of truncating it,
because a truncated tail loses the closing flag and every frame fails for a reason that has nothing to do
with the impairment under test.

## Decision

**Synthetic golden vectors and channel-model tests now; a real off-air corpus as explicitly-scoped,
low-priority future work with a written procedure for adding it.**

Rules:

1. **What is committed:** synthesised modulator output for known bit patterns (all three modes once they
   exist), HDLC bit-stream vectors, CRC/FCS vectors, FX.25 correlation tag and RS parity vectors, and
   scrambler/descrambler sequences. All generated deterministically by test code or checked in as small
   deterministic files with a `CC0-1.0` declaration, since they contain no third-party content.
2. **What is not committed:** real captures, for now.
3. **The channel model is explicit and parameterised**, not a single fixed case: SNR is a test parameter,
   offset is drawn from a stated distribution, sample-rate error is a stated percentage. A test that pins one
   SNR is weaker than one that sweeps, and the acceptance criteria in each milestone name their numbers.
4. **The upgrade path is written down** so it is a task rather than an aspiration:
   - Capture with a known transmitter: log the frame payloads transmitted (the app can emit its own), the
     mode, the sample rate, the radio, the antenna, and the approximate SNR if measurable.
   - Trim to frame-burst windows; keep ~2–5 s per capture.
   - Normalise level without clipping, keep the sample rate as captured.
   - Store under `AetherAprs.Tests/Assets/OffAir/` with a `.license` sidecar per REUSE, recording provenance,
     date, transmitter callsign (with consent), and the payloads present.
   - Register each file in a corpus index with its expected decode count, so a test can assert "decodes
     18/20 frames" rather than "decodes something".
   - Tests skip when the corpus directory is absent, mirroring the existing pattern in `VersionScriptTests` and
     `SbomTests` which self-skip without `bash`/`python3`.
5. **The corpus is an acceptance upgrade, not an acceptance substitute.** A milestone does not pass by
   decoding a real capture if the channel-model criteria fail; the model is the contract, and real captures
   are the reality check that can rescind it.
6. **Priority is explicitly low.** It is valuable, it is not blocking, and it should not displace any
   milestone. A maintainer picking it up has everything needed to start.

## Alternatives considered

- **Ship a real corpus immediately.** The strongest possible verification. Rejected: no captures exist, and
  provenance/licensing for other operators' transmissions needs consent and record-keeping that would delay
  M1 for a benefit it cannot yet use (the decoders do not exist).
- **Generate "realistic" captures with a more elaborate simulator** (nonlinearity, filter shapes, companding).
  Genuinely useful, and a middle path. Rejected for now as building a second, more speculative model — every
  parameter invented is a parameter that can be tuned until the decoder passes, which is self-deception.
- **Record our own transmissions only.** Solves provenance neatly (own callsign, own consent). Attractive and
  cheap; it still requires hardware, an audio path and a time commitment, and it produces a corpus with one
  transmitter's characteristics. Noted as the easiest way to start.
- **Rely on users to report failures.** No committed assets, no reproducibility. Rejected, though diagnostics
  exports (`ModemStatistics`) are the useful complement.
- **No corpus ever.** Would leave the roadmap permanently unvalidated against reality. Rejected as a
  deliberate deferral, not an omission.

## Consequences

- Positive: CI is deterministic, fast and self-contained, with no licensing questions.
- Positive: the deferral is documented with a procedure, so it is a task with a definition of done rather
  than a vague wish.
- Positive: the channel model being parameterised means the acceptance criteria are measurements, not
  impressions.
- Negative: the risk this ADR exists to mitigate — "green in CI, marginal in the field" — remains live until
  the corpus exists. Every milestone's falsification note is written knowing this.
- Negative: a future maintainer must do the capture work to close the gap, and it is the kind of task that
  gets postponed. Recording it here is the only mitigation available.
- Neutral: no production code is affected; the change is entirely in test assets and their declarations.

## Revisit if

Real-world reports accumulate that the synthetic model does not explain — at which point the corpus stops
being low priority and becomes the next milestone's first task. Equally, once any milestone has stable
decoders, capturing the author's own transmissions is cheap enough that it should simply be done rather than
scheduled.
