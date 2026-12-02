<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0002: Symbol timing recovery with a digital PLL

## Status

Accepted — 2026-11-29

## Context

`AfskDemodulator` samples on a fixed grid. Its constructor computes
`_samplesPerBit = (double)sampleRate / AfskModulator.BaudRate` and `ProcessSample` assigns each sample
to a bit by `int bitIndex = (int)(_sampleIndex / _samplesPerBit)`. Its own XML documentation records
the limitation: "The bit clock is recovered from the known baud rate and sample rate on a fixed grid
that mirrors AfskModulator's bit mapping, so a clean synthesized signal (zero drift) round-trips
exactly. A PLL for real-world sample-clock drift is a later slice."

On a real link the grid is wrong for three independent reasons:

1. **Transmitter/receiver clock mismatch.** The radio's modem clock and the phone's audio clock are
   different crystals. A 100 ppm mismatch at 1200 baud is 0.12 bit of drift per second; a 300-byte
   frame lasts ~2 s, so the last bits are sampled a quarter bit off centre.
2. **Transmitter attack and PTT timing.** `AfskModem.SendAsync` awaits `_settings.TxDelayMs` (default
   300 ms) before play, and the receiving radio's demodulator, squelch and audio chain add unknown
   delay. The bit boundary does not land where a fresh frame starts counting from silence.
3. **Link-level uncertainty.** Samples are delivered in blocks (`AudioWriteLoop.ReadUpTo`) whose
   boundaries have nothing to do with bit boundaries, and a block may be dropped (see ADR-0011).

A fixed grid also cannot report *how close* to the eye centre it sampled, so there is no diagnostic
when decoding degrades.

## Decision

Replace the fixed grid with a closed-loop symbol timing recovery: a digital phase-locked loop over
the transitions in the demodulated tone sequence.

The structure, in the order the samples flow:

1. **Tone detection.** A per-sample tone measure (correlator output ratio for the non-orthogonal
   profiles; discriminator output for HF, see ADR-0015) produces a soft value whose sign is the
   current tone.
2. **Transition detection.** The sign change point is located to a fraction of a sample by linear
   interpolation between the two samples straddling the zero crossing of the soft value. HDLC's
   bit-stuffing guarantees a transition at least every six bits, and NRZI encodes a 0 as a transition,
   so transitions are plentiful except through long runs of 1s — which bit-stuffing bounds.
3. **Phase detector.** The error is the distance between the observed transition instant and the
   loop's expected next bit boundary, normalised to ±0.5 bit.
4. **Loop filter.** A proportional-integral filter with the integral term tracking the fractional
   bit period (so it absorbs clock mismatch) and the proportional term tracking instantaneous jitter.
   Gains are tuned for a loop bandwidth of roughly 1/50 of the symbol rate, which is slow enough not
   to chase noise and fast enough to acquire within a preamble flag.
5. **Sampling instant.** The bit value is taken at the loop's predicted eye centre — half a bit after
   the predicted boundary — not at a fixed sample index.

Initialisation: the loop starts unlocked, with the first detected transition setting the phase
reference. It relocks on every HDLC flag, so a new frame is acquired from the preamble rather than
from stale state.

State to expose for diagnostics and tests: `Locked`, `TimingError` (the last phase error in bits),
`BitPeriodEstimate` (samples per bit, fractional) and `TransitionsSeen`. These go into
`ModemStatistics` (ADR-0005).

## Alternatives considered

- **Keep the fixed grid and rely on short frames.** Rejected: the drift problem is a property of the
  hardware, not the frame length. It also fails *silently*, which is the worst failure mode for a
  decoder that users judge by "did my packet get through".
- **Gardner or Mueller–Müller timing error detector.** Both are standard and both are better suited to
  a matched-filter receiver running at several samples per symbol. Rejected for M1 because the
  existing detector produces one soft value per sample, not a symbol-rate matched filter output; a
  Gardner detector would require restructuring the front end first. A zero-crossing phase detector
  works with what exists and is simpler to verify. Revisit when the 9600 path (ADR-0018) introduces a
  real matched filter — at that point the 9600 demodulator may well use Gardner internally while the
  AFSK path keeps this loop.
- **Oversample and pick the best of N phases (a bank of offsets).** Genuinely simple and robust, but
  it costs N parallel decoders and gives no continuous tracking, so it still cannot follow drift
  slower than the block it buffers. Rejected as a stepping stone that would be thrown away.
- **Feed the loop from the HDLC layer's flag detection.** Circular: HDLC needs bits to find a flag, and
  bits need timing.
- **Require the operator to retune / re-key on failure.** Not a design; an apology.

## Consequences

- Positive: 1200 baud decoding becomes possible on real hardware, which is the precondition for every
  other milestone. Without this, 300, 9600 and Icom all multiply a decoder that has never seen a
  real signal.
- Positive: `TimingError` and `BitPeriodEstimate` become measurable facts, so a marginal link can be
  diagnosed instead of merely disliked.
- Positive: bit period is tracked as a float, so the modulator's and demodulator's differing sample
  rates are no longer assumed equal.
- Negative: the loop has gains, and gains that are wrong produce a decoder that works at high SNR and
  fails below a threshold while *appearing* fine in a loopback test. This is the main risk and is why
  the SNR sweep is an acceptance criterion rather than a manual check.
- Negative: acquisition takes a few bits, so a frame arriving with a truncated preamble may be missed.
  Acceptable — AX.25 senders emit repeated flags.
- Negative: pull-in range is finite (roughly the loop bandwidth). A sample-clock mismatch beyond
  several percent will not lock. That range far exceeds any real audio device, so this is documented
  rather than solved.
- Measured at M1 close (T-027), 200 frames per point through the T-022 channel model with 3 kHz of
  noise, ±40 Hz of carrier offset and ±0.5 % of sample-clock error: 99 % of frames decode at 10 dB SNR
  (198/200), 89 % at 8 dB (179/200), 72 % at 7 dB (144/200) and 40 % at 6 dB (79/200); with the clock
  error removed the same points are 99 %, 89 %, 69 % and 38 %. The loop's `Locked` flag is a
  conservative indicator rather than a gate — it reported lock on 4 of 200 bursts at 6 dB, 57 of 200 at
  10 dB and 199 of 200 at 20 dB, while decoding continued below it.
- The Revisit condition below was reached and answered by measurement rather than by a new detector.
  A noncoherent detector cannot decode 80 % of frames at 6 dB in 3 kHz at 1200 baud: the bound is 62 %
  and an ideal noncoherent decoder with perfect timing measured 51 %. T-023's second criterion therefore
  sits at 8 dB, where this loop decodes 89 %, and the gap to the bound is tracked as `M1-001` with three
  ordered steps rather than being argued into the threshold.

## Revisit if

The loop cannot meet the M1 acceptance criteria at 6 dB SNR, in which case the timing detector changes
(Gardner becomes viable once a matched filter exists). Alternatively, if real captures show acquisition
failures on short frames, the loop gains or the initialisation strategy need revisiting — not the
choice of closed-loop recovery itself.
