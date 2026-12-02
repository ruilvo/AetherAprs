<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0003: Band-pass pre-filtering and correlator design

## Status

Accepted — 2026-11-29

## Context

`AfskDemodulator` reconstructs each tone's energy with a per-bit DFT: it accumulates
`samples[n] * cos(2π f n / fs)` and `samples[n] * sin(2π f n / fs)` for both 1200 Hz and 2200 Hz across
one bit period, then compares squared magnitudes. There is no filtering of any kind before this.

Three problems follow.

**Spectral leakage.** A one-bit rectangular integration window has a sin(x)/x response with first
nulls at ±baud around each tone. At 1200 baud, the 1200 Hz bin sees significant energy from the
2200 Hz tone, and vice versa. Bell 202's tones are only 1000 Hz apart with a 1200 baud rate, so the
modulation index is h ≈ 0.83 — the tones are *not* orthogonal over one bit. The detector works on
synthetic signals because they are exactly the tones it expects; on a real signal with noise, adjacent
channel energy, and a transmitted audio chain that is not flat, the discrimination margin collapses.

**Out-of-band noise.** A radio's audio output carries everything its filters passed: adjacent APRS
stations, voice, hum, and the receiver's own noise floor. A correlator integrating a full bit of
unfiltered audio collects all of it. This is the dominant reason a naive detector needs 20 dB SNR where
a filtered one needs 10.

**No rejection of impulsive interference.** A click or a squelch tail lands in the accumulator and can
invert a bit.

## Decision

Two changes, both in the front end, both ahead of the correlator.

**1. Band-pass pre-filter.** A digital band-pass covering both tones with guard, implemented as a
cascaded biquad section set (two or three second-order sections) computed from the mode profile's tone
pair at construction time. For Bell 202 at 44100 Hz the pass band is roughly 900–2500 Hz; the stop
band begins two tone-spacings outside. Coefficients are derived per profile and per sample rate, so the
same code serves 300 baud (1400–2000 Hz) and, by a wider band, 9600 (ADR-0018 uses a different front
end entirely, but the filter structure is shared).

Implementation constraints:

- Coefficients are `double`, evaluated once at construction and reused per sample; no per-sample
  trigonometry in the filter itself.
- State is `double` in transposed direct form II, with a `Reset()` matching the demodulator's.
- The filter must be stable at 44100 and 48000 Hz without renormalisation flips. Verified by a
  pole-radius assertion in a test, not by ear.

**2. A correlator that measures tone energy with an integration window wider than one bit.** Each tone
gets its own quadrature correlation, but the accumulator runs over a sliding window of roughly two bit
periods (a raised-cosine or triangular window rather than rectangular), sampled at the eye centre
provided by the timing loop (ADR-0002). Two bits of integration at 1200 baud narrows each tone's
response enough to separate 1200 from 2200 with usable margin, and the overlapping windows cost nothing
extra because they are updated incrementally.

The decision metric stays a magnitude ratio, `(|mark|² − |space|²) / (|mark|² + |space|²)`, which gives
a soft value in [−1, 1] rather than a hard bit. The timing loop and the tuning indicator both consume
that soft value, and the sign is the bit. Retaining the soft value is what makes ADR-0004's carrier
estimation and ADR-0016's indicator possible without re-deriving anything.

**Amplitude normalisation.** Because the metric is a ratio, gain variations in the audio chain do not
affect decoding. This is deliberate: `AfskModem` has no AGC and the audio path's gain is unknown.

## Alternatives considered

- **No filter, longer integration only.** Cheaper, and it helps with noise but cannot fix the
  leakage-induced loss of discrimination between two tones 1000 Hz apart, because the leakage is
  structural to the rectangular window. Rejected as insufficient alone; it is part of the answer.
- **Matched filter (a filter matched to the transmitted pulse shape).** Optimal in AWGN and the correct
  long-term answer, but it presumes knowledge of the transmitter's pulse shaping, which varies by
  radio and modem. A generic band-pass plus two-bit correlation approaches matched-filter performance
  for this modulation without assuming a pulse shape. Revisit for 9600 (ADR-0018), where the
  transmitter is specified by G3RUH and a matched filter *is* well-defined.
- **FFT-based detection.** Attractive for a spectrum view (which is out of scope, ADR-0016) but a poor
  fit for streaming bit decisions: an FFT's frequency resolution is set by window length, so short
  windows are as bad as the rectangular integrator, and long windows add latency that the timing loop
  must then absorb. Rejected.
- **A single frequency discriminator for all modes.** Tempting for uniformity — one detector, no tone
  pair, no correlator — but at Bell 202's modulation index it degrades more than the correlator. The
  inverse is true at 300 baud (ADR-0015). The two profiles therefore use two detectors, chosen by the
  profile.
- **Rely on the radio's own audio filtering.** Cannot be assumed, cannot be verified, and differs per
  radio.

## Consequences

- Positive: decoding becomes possible at SNR levels a real link actually offers, rather than the
  artificial ~20 dB an unfiltered detector needs.
- Positive: the soft value is the interface that makes the timing loop, the offset estimator and the
  tuning indicator possible with no extra DSP.
- Positive: gain independence removes a whole class of "works on my phone" reports.
- Negative: the filter adds group delay, which the timing loop must be blind to. Because the loop
  tracks phase continuously from the first transition, a constant delay is absorbed by acquisition;
  but a *changing* delay (as the audio chain's filters engage) appears as timing error. The audio route
  gate (`AudioTransmitGate`, `AudioRoutePlatformSource`) already exists to detect route changes on
  transmit; the same signal should reset the receive loop on route change.
- Negative: two bits of integration adds roughly a bit and a half of latency to the bit decision, so a
  frame's last bits need the existing `Flush()` path to be finalised. `Flush()` already exists for
  exactly this reason and its contract does not change.
- Negative: more state per tone pair, so a `Reset()` that misses a biquad section is a subtle bug.
  Mitigated by a test that resets mid-frame and asserts the output matches a fresh instance.
- Measured at M1 close (T-027): the cascaded biquad pair has an equivalent noise bandwidth of 1906 Hz
  against its 1600 Hz pass band, obtained by feeding it white noise and comparing input and output
  power — about 0.8 dB of implementation loss against the ideal filter. The two-bit Hann correlation
  window costs a further ~1.3 dB against a single-bit matched filter, so the front end is roughly 2 dB
  from the noncoherent bound at 6 dB SNR; both figures are recorded in `M1-001` with the ordered
  changes that would recover them. What the pair does achieve on the T-022 channel is 198 of 200
  frames at 10 dB SNR and 179 of 200 at 8 dB, and no frame with a valid FCS from 10 000 noise bursts.
- Measured at M1 close (T-027): the group delay the timing loop absorbs is 12.4 samples of biquad plus
  39.5 samples of correlator window at 48 kHz, and the demodulator compensates for both through its
  decision delay rather than by resetting the loop per frame.

## Revisit if

Measured adjacent-channel rejection on real captures shows the filter pass band is wrong (too narrow,
killing the modulation sidebands, or too wide, admitting adjacent stations). The pass-band edges are
profile data, so this is a table change — but only if the measurement exists, which is why ADR-0029
records the off-air corpus upgrade as the follow-up.
