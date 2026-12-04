<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0013: FX.25 receive always on, at the HDLC/AX.25 boundary

## Status

Accepted — 2026-11-29

## Context

FX.25 wraps a standard AX.25 frame in a forward-error-correcting envelope: a correlation tag that
identifies the format and its Reed–Solomon code, followed by the AX.25 information bytes plus RS parity,
all bit-stuffed and HDLC-framed like any other frame. A receiver that does not know about FX.25 sees an
HDLC frame whose payload fails the FCS check; a receiver that does sees either the original AX.25 frame
(few errors) or a corrected one (up to the parity limit).

`HdlcDeframer` in `AetherAprs/Modems/Afsk/HdlcFramer.cs` is exactly the right insertion point: it detects
flags, removes bit-stuffing, strips the two FCS bytes and returns the payload. It has no notion of baud,
tones or modulation — it is the baud-agnostic boundary the rest of the modem hangs off. Everything above
it (`Ax25Parser.ParseFrame`) expects a plain AX.25 frame.

Two decisions have to be made: where the FX.25 logic sits, and whether the operator can turn it off.

## Decision

**Receive-side FX.25 is always enabled on soundcard ports, implemented between the HDLC deframer and the
AX.25 parser.**

Placement, in bytes as they flow:

```
correlator → bits → HdlcDeframer (flags, unstuffing) → [Fx25Decoder?] → Ax25Parser.ParseFrame
```

Rules:

1. **Attempt plain AX.25 first, then FX.25.** The deframer's output is offered to a two-stage consumer:
   if the bytes start with a valid FX.25 correlation tag, run `Fx25Decoder` (tag → RS block → corrected
   AX.25 bytes → FCS check). Otherwise treat the bytes as a plain AX.25 frame exactly as today. This
   ordering matters because a plain frame can never begin with a valid correlation tag by accident — the
   tags are chosen from a set whose low bits are deliberately non-uniform, and any candidate must also
   pass the FCS after correction. A false positive therefore requires corrupting a plain frame into a
   valid tag *and* passing RS and FCS, which is the same negligible probability as a random frame passing
   FCS.
2. **No setting exists to disable receive.** It is a strict superset of today's behaviour and costs one
   comparison per frame for plain traffic. A setting whose "off" value can only lose packets is not a
   feature, it is a support burden.
3. **Correction is reported, not silent.** `ModemStatistics` gains `Fx25FramesDecoded` and
   `Fx25CorrectedBytes`. A frame that needed correction is materially weaker than one that did not, and
   an operator watching the tuning indicator should be able to see the difference between "decoding
   cleanly" and "decoding because of FEC".
4. **RS parameters come from the correlation tag**, not from configuration. FX.25 defines a small set of
   permitted codes (interleaved block lengths and parity sizes); the decoder supports those and treats an
   unknown tag as "not FX.25", never as an error that discards the frame.
5. **The decoder is pure and synchronous.** Input bytes, output bytes or null. No logging inside, no
   allocation of a new array per corrected byte where a span will do. It is called once per frame; it must
   not throw on malformed input, because malformed input is the normal case on a noisy channel.
6. **Bounded work.** The RS block size is capped by the tag's own definition; there is no configuration
   that can make decode time unbounded. This matters because of ADR-0011: decode now runs on the DSP
   worker, and a frame that stalls the worker causes drops.
7. **KISS ports do not get FX.25 at all** — see ADR-0014. This ADR's insertion point is the soundcard
   demodulator's output path, which KISS ports do not traverse.

## Alternatives considered

- **Place FX.25 above the AX.25 parser.** Impossible — the parser needs a valid AX.25 frame, and FX.25's
  envelope is not one.
- **Place FX.25 below the deframer (operating on bits).** Would have to reimplement flag detection and
  unstuffing, duplicating the deframer. Rejected as both wasteful and a source of two subtly different
  frame boundaries.
- **A separate demodulator/port for FX.25.** Would double the DSP for no reason and force the operator to
  choose something they cannot know in advance. Rejected.
- **Make receive opt-in per port.** Rejected above: it can only lose packets, and the "off" case is not
  faster in any way that matters.
- **Report nothing about corrections.** Simpler. Rejected: without `Fx25CorrectedBytes`, a marginal link
  looks identical to a clean one until it fails completely, and the tuning indicator loses its most
  useful secondary signal.
- **A full FEC framework** (LDPC, convolutional, pluggable). FX.25 specifies Reed–Solomon over GF(256);
  a framework would be invented work with no second consumer. Rejected.

## Consequences

- Positive: decoding improves on exactly the marginal channels this roadmap is otherwise tuning for, at
  the cost of one tag comparison on clean traffic.
- Positive: transparent interoperability — an FX.25 station's frames decode, and a plain station's frames
  decode, with no configuration and no per-peer knowledge.
- Positive: `Fx25Decoder` is trivially unit-testable with golden vectors, independent of DSP.
- Negative: `ReedSolomonCodec` is real arithmetic (GF(256) log/antilog tables, Berlekamp–Massey or
  equivalent). It is well-trodden but easy to get subtly wrong, so the golden-vector tests are mandatory,
  not optional, and must include vectors generated independently of the implementation.
- Negative: a plain AX.25 frame that happens to produce a valid tag after corruption is now processed
  twice (as FX.25, fail, then as plain AX.25, fail FCS). Negligible CPU, no behavioural harm.
- Neutral: `HdlcFramer`/`HdlcDeframer` are untouched. Their tests stay green, which is the cheapest
  possible signal that the boundary was chosen correctly.
- Measured: at 8 dB SNR on a 3 kHz channel with ±40 Hz carrier offset and ±0.5 % sample-rate error
  (`Fx25AcceptanceTests`, 50 frames per arm, fixed seed 20261204), a 48-byte information field decodes
  **86 % (43/50) plain** versus **80 % (40/50)** with the best-fit FX.25 block (`Data128Check16`,
  2.4× airtime). Forward error correction repaired 0–5 frames per run — the outer HDLC envelope, not the
  Reed–Solomon stage, decides whether a frame is heard — so receive-side FX.25 is, on this channel, a tiny
  net **loss** (equivalent ≈ −1 dB) rather than a gain. Receive is still not switched off: it costs one
  tag comparison on clean traffic, is required for interoperability, and does recover the occasional
  frame whose errors land inside the parity budget. The negative result is the reason T-043 withdrew
  FX.25 transmit (ADR-0014); it is not a reason to drop receive.


## Revisit if

FX.25 becomes common enough on the target networks that receive-only support is insufficient (transmit
default changes are ADR-0014's business), or if a real capture shows a false-positive tag occurrence that
the probability argument above says cannot happen — in which case the tag match needs a stricter
secondary check.
