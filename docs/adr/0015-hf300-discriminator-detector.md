<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0015: HF 300 profile and discriminator detector

## Status

Accepted — 2026-11-29

## Context

HF APRS conventionally uses 300 baud with a 200 Hz shift on 1600/1800 Hz (mark/space) — the "HF APRS"
mode popularised on 30 m and other HF bands. It is a different modulation regime from Bell 202:

| | Bell 202 | HF 300 |
|---|---|---|
| Baud | 1200 | 300 |
| Tones | 1200 / 2200 Hz | 1600 / 1800 Hz |
| Shift | 1000 Hz | 200 Hz |
| Modulation index h = shift/baud | ≈ 0.83 | ≈ 0.67 |
| Bit period at 44100 Hz | 36.75 samples | 147 samples |

The modulation index matters. For *orthogonal* FSK (h ≈ 0.5 and higher) a correlator matched to each tone
separates them cleanly. At h ≈ 0.67 with a one-bit window the two tones are not orthogonal — their
integrands overlap substantially — and a per-bit correlator at 300 baud produces a soft value with very
little margin. This is the opposite of the Bell 202 case in ADR-0003, where a wider integration window
rescues the correlator.

A further difference: at 300 baud each bit lasts 3.3 ms, so a 200 Hz shift is only 0.67 of a cycle inside
one bit. Detecting the *frequency* — how fast the phase advances — is more natural than comparing tone
energies, and it is what every HF soundmodem in practice does.

## Decision

Add an `Hf300` profile with mark 1600 Hz, space 1800 Hz, 300 baud, and give it a **frequency
discriminator detector** rather than the correlator.

Detector design:

1. **Quadrature down-conversion at the profile's centre frequency** (1700 Hz, midway between the tones),
   with the same band-pass pre-filter structure as ADR-0003 but a much narrower band (roughly 1400–2000 Hz).
   Down-converting at the centre means the mark and space appear as ±100 Hz baseband.
2. **Instantaneous frequency from phase difference.** `f[n] = (θ[n] − θ[n−1]) · fs / 2π`, computed from the
   complex baseband signal via a four-quadrant arctangent of the conjugate product
   `z[n] · conj(z[n−1])`. This is the standard discriminator and it is immune to amplitude, which matters
   because HF fading changes amplitude constantly.
3. **Integration over a fraction of a bit, not a whole one.** The discriminator output is averaged over
   roughly half a bit period around the symbol instant (provided by the timing loop, ADR-0002), which
   rejects noise above the bit rate without smearing adjacent bits. The exact fraction is profile data.
4. **Decision threshold at zero** (centre frequency), with hysteresis. Because the shift is symmetrical
   about the centre, zero is the natural threshold, and the soft value is the integrated frequency in Hz —
   directly interpretable, which is what makes the tuning indicator (ADR-0016) a trivial readout.
5. **AFC integration.** The discriminator's own centre-frequency estimate is a better carrier-offset
   sensor than a correlator ratio (ADR-0004), so the HF profile's offset estimator uses the discriminator's
   mean output over a window. Bounds are wider (±200 Hz, ADR-0004) because HF operators genuinely sit off
   frequency.
6. **Fading tolerance.** The detector is amplitude-independent by construction (phase-difference), so a
   two-tap fading channel model does not need an AGC. This is the reason this detector is chosen over the
   correlator even though the correlator could be made to work with a much longer integration window.
7. **`TuneOffsetHz` shifts both tones** for both RX and TX (ADR-0004). On HF, dodging a nearby QRM
   carrier is routine, and an operator who can only shift on receive would receive a station nobody else
   can.

TX for HF: the same `AfskModulator` path with the profile's tones, but the profile carries a longer
default `TxDelayMs` (HF transceivers' ALC and relay timing, plus the common need to let a linear settle).
The operator's setting remains authoritative; the profile supplies the default only.

## Alternatives considered

- **Use the correlator for HF too, with a long integration window.** Uniformity is attractive — one
  detector, one code path. Rejected: at h ≈ 0.67 the correlator's margin is poor even with long windows,
  and long windows smear adjacent bits at 300 baud (3.3 ms per bit is short in absolute terms but the tones
  are only 100 Hz apart, so the required window is many bits, which destroys the bit rate). It also loses
  the amplitude immunity that makes fading survivable.
- **Use the discriminator for Bell 202 as well.** Would unify the code but degrade 1200 baud, where the
  correlator with two-bit integration is genuinely better. Rejected; the profile selects the detector, and
  that is the point of ADR-0007.
- **Both detectors running in parallel with a vote.** Doubles the work for a marginal-gain hope, and makes
  the soft value meaningless. Rejected.
- **Auto-detect HF versus 1200 on receive.** Explicitly rejected: one mode per port, and a detector that
  guesses is a detector with an untested third state. The operator knows which network they are on.
- **Wider 500 Hz shift HF variants (some regions/networks).** Not planned. If needed it is a catalog row
  and a profile, which is exactly what this design allows — but adding it without demand multiplies test
  surface.

## Consequences

- Positive: HF becomes a real feature rather than a degraded 1200-baud setting.
- Positive: the frequency discriminator's output is in Hz, so the tuning indicator (ADR-0016) is nearly
  free and its numeric meaning is exact.
- Positive: amplitude independence means HF fading does not need an AGC, which is a major simplification.
- Negative: a second detector implementation to test and maintain. Mitigated by both detectors implementing
  one interface and sharing the timing loop, offset estimator plumbing and statistics.
- Negative: two detectors means two sets of acceptance thresholds and two places for a subtle DSP bug.
  The mitigation is that the M1 acceptance tests must still pass with the M4 code in place (stated as an
  M4 acceptance criterion), so the HF work cannot regress 1200.
- Negative: the discriminator's arctangent is expensive per sample. At 44100 Hz that is 44100 `atan2`
  calls per second per port. Acceptable, but it is the reason ADR-0011's DSP worker exists; a naive
  inline implementation would be felt.
- Neutral: no persisted change beyond `TuneOffsetHz` (M2) and the `Hf300` mode name.

### Measured outcome (T-051, 2026-12-05)

**The falsification condition fired: the discriminator did not meet the HF criteria, and
the mode ships on the correlator with a narrower documented tolerance.**

The measurement is the defined channel of §9.4, not the air: 3 kHz of additive noise, a
±40 Hz carrier offset, a ±0.3 % clock error, 100-frame bursts, 10 dB SNR, and a two-tap
fading variant. The bar was 90 % decoded at 10 dB and 80 % under fading.

| Detector | 10 dB, no fading | 10 dB, two-tap fading | ±40 Hz | ±60 Hz |
|---|---|---|---|---|
| Correlator on 1600/1800 Hz | 98 / 100 | 93 / 100 | 98 / 100 | 65 / 100 |
| Discriminator on 1600/1800 Hz | 0 / 100 | 0 / 100 | 0 / 100 | 0 / 100 |

The offset estimate on the correlator path is within 1.13 Hz worst case (0.39 Hz RMS) over
50 raised-cosine bursts at 20 dB, so the tuning indicator is exact.

The discriminator's eye is correct — sampled at the true eye centre it decodes 1350 of 1350
bits down to 10 dB. What fails is the *shared* symbol-timing loop (ADR-0002) at 300 baud: the
discriminator's half-symbol-averaged frequency is a slow ramp through zero rather than the
correlator's sharp energy ratio, and the DPLL slips a whole bit under noise and loses frame
alignment. A detector that is correct at the eye but that the clock cannot follow is not a
working receiver.

**Decision.** `Hf300` selects `DetectorKind.Correlator`. The HF tuning tolerance is
documented as **±40 Hz**, not the ±60 Hz the decision hoped for: at ±60 Hz the correlator
drops to 65 %, because a 200 Hz shift inside a two-bit window puts too much of each tone into
the other's pass band. The operator's tuning indicator (ADR-0016) exists to get inside the
window. The `DiscriminatorDetector` built in T-046 stays in the tree, tested, and selectable
by a profile; it is not the catalog's HF choice.

The 1200-baud path is unchanged: T-023's four acceptance tests and its 5 Hz RMS offset bound
pass with the correlator still selected for Bell 202. Two timing-loop changes were needed to
make 300 baud trackable and neither touches a 40-sample Bell 202 bit: the integral gain is
scaled by bit period so the time constant is constant in bits, and the offset-estimator timing
gate is widened to a quarter bit to admit HF's longer coast between transitions.

## Revisit if

Measured performance on real HF captures is materially worse than the synthetic model predicts — which is
likely, since HF is the hardest channel in this roadmap. The response would be a more sophisticated
detector (multi-symbol integration, a Viterbi/sequence detector over the discriminator output) as its own
ADR, after a measurement exists rather than in anticipation of one.
