<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0018: 9600 G3RUH as scrambled baseband FSK

## Status

Accepted — 2026-11-29

## Context

9600 baud packet radio does not use AFSK. At 9600 baud there is no pair of audio tones to detect: the data
is transmitted as a baseband waveform where one symbol polarity is one bit, i.e. FSK with the carrier at
the channel centre and roughly ±4.8 kHz deviation — wide enough that the two states are well separated in
time rather than in frequency. With AFSK at 9600 baud the tone spacing would have to exceed 9600 Hz, which
no voice-band channel carries.

The standard is G3RUH's: **scrambled** baseband FSK. The scrambler is essential, not decorative. A
descrambler cannot recover symbol timing from a long run of identical bits; HDLC's bit-stuffing bounds
runs of 1s but a payload of zero bytes produces long runs of 0s, whose transitions after NRZI are
unbounded. The G3RUH scrambler (a 17-bit LFSR, `x^17 + x^12 + 1`) whitens the data so transitions are
guaranteed frequently, which is what makes clock recovery possible — the same job ADR-0002's timing loop
does on AFSK, but here the timing loop depends on the scrambler working.

Order of operations, transmit: AX.25 bytes → HDLC framing and bit-stuffing (unchanged) → **scramble** →
NRZI → baseband waveform. Receive is the mirror. Scrambling before NRZI matters: the scrambler output must
be what NRZI encodes, or the descrambler's output will not match the framer's input.

The self-synchronising property is the crux: the descrambler recovers by feeding the received bit stream
into its own LFSR, so any initial state converges after the register length (17 bits). No preamble beyond
the HDLC flags is required, and a receiver that joins mid-frame locks within a few bits.

## Decision

Add `G3Ruh_9600` as a profile with a distinct modulator, demodulator front end and scrambler.

**Modulator.** `BasebandFskModulator`: for each symbol, emit a sinusoid whose instantaneous frequency is
`centre + deviation` or `centre − deviation` where the bit (after scrambling and NRZI) selects the sign.
Centre is the channel centre — in baseband terms, zero — so the emitted waveform is a sinusoid around DC
with ±4800 Hz deviation, and the sample rate must be well above the deviation (ADR-0017). Phase is
continuous across symbols, as in the existing `AfskModulator`, so no clicks appear at transitions.

**Scrambler.** `G3RuhScrambler` / `G3RuhDescrambler`: a 17-bit shift register with feedback
`x^17 + x^12 + 1`, applied bit-serial. Both are separate, testable types with no DSP dependency:
scramble followed by descramble must be bit-exact for arbitrary input including starting from an
arbitrary register state, and the descrambler must converge within 17 bits from any initial state.

**Demodulator.** `BasebandFskDemodulator`: a low-pass/matched filter, then a frequency discriminator (the
same phase-difference technique as ADR-0015, which is why that detector is built early), then a slicer at
zero, then timing recovery (ADR-0002), then NRZI decoding, then descrambling, then the existing
`HdlcDeframer`. The matched filter is genuinely matched here — unlike AFSK, G3RUH specifies the transmitted
pulse shape — so it is a proper matched filter rather than the generic band-pass of ADR-0003.

**Why the slicer is a separate type.** Its threshold and hysteresis are the single most
performance-sensitive parameters in the mode, and they must be testable and tunable without touching the
demodulator's plumbing.

**Sample rate.** The profile's floor is 44100 Hz (ADR-0017). 48000 is preferred when available.

## Alternatives considered

- **AFSK for 9600.** Physically impossible in a voice channel, as above. Rejected.
- **Skip the scrambler.** Would work on loopback with favourable data and fail on real traffic with runs of
  identical bits — the worst possible failure mode (intermittent, data-dependent). Also non-standard:
  no other station could decode it. Rejected absolutely.
- **Scramble after NRZI.** Wrong order; the descrambler would then be decoding NRZI-modified bits and the
  output would not be the framer's input. Rejected — noted explicitly because it is an easy mistake and a
  test asserts the order indirectly (a known bit pattern must produce the known scrambled-NRZI sequence).
- **A PLL-based symbol timing recovery specific to baseband.** Would duplicate ADR-0002's loop for no gain;
  the loop is already generic over soft values. Rejected.
- **Implement 9600 only over KISS (i.e. defer entirely).** Viable, and it is what many apps do. Rejected
  because the roadmap's aim is a real software modem, and because loopback verification is achievable even
  when real hardware paths are marginal.
- **A full Viterbi detector over the channel.** Would improve weak-signal performance. Deferred: a slicer
  is the standard G3RUH receiver and the measurement to justify more does not exist yet.

## Consequences

- Positive: a real 9600 implementation, verifiable in loopback, with the scrambler and slicer independently
  testable.
- Positive: the phase-difference discriminator and the timing loop are shared with HF 300, so M5's DSP cost
  is lower than it looks — the genuinely new parts are the matched filter, the slicer and the scrambler.
- Negative: the "one DSP stack" principle gets its first real test, because this mode is *not* AFSK. The
  profile's `Modulator`/`Detector` kinds exist precisely so this does not become an `if` in the modem, but
  the modulator implementations diverge substantially.
- Negative: the mode will be non-functional through most real audio paths (phone speaker/microphone, and
  probably Icom network audio — ADR-0026). It is a mode that works over USB interfaces and line-level paths and
  fails elsewhere. That must be stated in the UI and in `README.md`, not discovered.
- Negative: two more classes in a codebase whose rule is one type per file, and the architecture suite keys
  on file names. Mechanical, but it means the new files must be named for exactly their types.
- Neutral: no persisted change beyond the `G3Ruh_9600` mode name.

### M5 gate, as measured

Measured on the defined synthetic channel (ADR-0029), not off the air. Loopback at
44100 Hz and 48000 Hz, 200-frame bursts, 15 dB additive noise and ±0.2 % sample-clock
error, decodes **200/200 frames (100 %, bar 95 %)** at both rates. Ten mebibytes of
scrambled data round-trip bit-exact. A 300–3000 Hz voice-band path fails loudly: frame
error above 90 %, no false frame passing its FCS, and a low symbol-confidence statistic.

Falsification resolved in M5: the shared `SymbolTimingLoop`'s integral (period) term chased
the spurious zero crossings of the shaped baseband edges and walked the bit grid off the
symbols, capping loopback well below the bar. The loop now takes an optional integral gain,
and the baseband demodulator runs phase-only; the AFSK modes keep the default integral term.
The loopback acceptance test is the measurement that forced this, as this ADR's Revisit-if
anticipated.

## Revisit if

Loopback cannot meet the 15 dB acceptance criterion, which would point at the matched filter or the slicer
rather than at the mode choice. Or if measurement on real hardware shows 44100 Hz is insufficient and the
floor must rise — ADR-0017's business, triggered from here.
