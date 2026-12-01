<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0026: 9600 over Icom network audio is unverified until measured

## Status

Accepted — 2026-11-29

## Context

The roadmap supports 9600 baud G3RUH (ADR-0018) and the IC-705 over its network link (ADR-0020). It is natural to assume
these combine: the radio's network audio in and out of the app's modem, no phone microphone, no speaker, no
acoustic coupling. Qualitatively that should be *better* than holding a phone next to a radio.

But "better than a microphone" is not the same as "wide enough". 9600-baud G3RUH occupies roughly 0–9600 Hz.
Voice-oriented network audio is very often band-limited and companded: 8 kHz or 16 kHz sampling, a codec
tuned for speech intelligibility, and filtering at the low end to remove rumble. Any of those would make
9600 impossible while leaving 1200 baud unaffected.

What is actually known, and what is not:

- **Known:** the IC-705 supports Wi-Fi audio and a USB audio interface; Icom's own remote software uses
  network audio in both directions over the same protocol generation; the radio's network audio works acceptably
  for voice.
- **Not known, and not verifiable without the radio:** the network audio path's sample rate, its codec, its
  bandwidth limit, and whether it applies any companding or noise processing. These are exactly the facts
  that determine whether 9600 can traverse it.

Honesty requires the roadmap to say so. A roadmap that promises "9600 over Wi-Fi" and then cannot deliver it
would be worse than one that says "probably, here is how we will find out".

Separately, the roadmap's declared position (ADR-0019) is to declare rather than probe. That applies to the
*operator-facing* behaviour; it does not forbid a one-off engineering measurement to learn a fact and record
it.

## Decision

**Treat 9600 over Icom network audio as an unverified claim. Define the measurement, run it during M6, and record the
result — whatever it is.**

Rules:

1. **No milestone acceptance criterion depends on 9600-over-network working.** M6's acceptance criteria are about
   control, keying, audio round-trip at 1200 baud, and diagnosability. The 9600 claim is separate.
2. **The measurement is defined in advance**, so the result is a fact rather than an impression:
   - Bring up an Icom network port with the `G3Ruh_9600` profile.
   - Transmit N=200 known frames from the app into the radio (the radio keyed, into a dummy load or with
     power at minimum) and decode them back at the same app instance through its own receive path — a
     loopback through the radio's audio chain in both directions.
   - Record: frames decoded, frames failing FCS, `DroppedBlocks`, negotiated audio rate and format from the
     session statistics, and the resulting frame error rate.
   - Repeat at 1200 baud as a control, which is expected to work; if the control fails, the measurement is
     invalid, not a 9600 result.
   - Repeat at the same sample settings over a USB audio interface as an upper reference, so the network result
     can be stated relative to a path known to be wideband.
3. **The result is recorded in the protocol notebook** (ADR-0021's companion document) with the firmware
   version, radio settings that affect audio (modulation input, filter width, AGC), and date. Without those
   details the number is not reproducible.
4. **The UI does not promise anything either way before the measurement.** The 9600 mode is offered on an
   Icom port whenever the session's negotiated rate meets ADR-0017's floor. If the radio reports a wide rate
   and the codec is nonetheless narrow, the note from ADR-0019 applies ("actual audio path determines
   usability") and the statistics show the failure.
5. **After the measurement, the app states what was measured.** If it works, `README.md` says 9600 over the network
   is supported on that model and firmware. If it does not, `README.md` says 9600 needs a wideband interface
   and lists network audio as not suitable — and the mode remains selectable (ADR-0019) but with an explicit
   note.
6. **A failed measurement is not a roadmap failure.** It resolves an unknown, which is a success. The only
   failure mode is shipping an unmeasured claim.

## Alternatives considered

- **Assume it works and commit to it.** Would produce a cleaner-sounding roadmap and a likely
  embarrassment. Rejected: the roadmap's purpose is to be a guide that survives contact with hardware.
- **Assume it does not work and exclude 9600 from Icom ports.** Over-conservative and probably wrong — if the
  radio streams 48 kHz PCM, 9600 will work fine, and excluding it would withhold a working feature.
- **Measure it now, before writing the roadmap.** Impossible without the radio in hand during planning, and
  the roadmap is needed to sequence the work that makes the measurement possible at all.
- **Leave it silently unspecified.** The worst option: the implication that a network port is at least as
  good as a microphone would stand unchallenged.
- **Add channel-capability probing to answer it automatically at runtime.** Rejected by ADR-0019; a
  one-off engineering measurement is not the same thing.

## Consequences

- Positive: the roadmap contains a falsifiable claim instead of an assumption, and resolving it is scheduled
  work rather than a vague hope.
- Positive: the measurement procedure doubles as the template for evaluating any future wideband path (a
  different radio, a Bluetooth link, a USB interface).
- Negative: the feature list cannot state 9600-over-network either way until M6 runs. Docs must wait, which is
  uncomfortable but correct.
- Negative: if it fails, the Icom port is a fine 1200-baud (and possibly 300-baud HF) remote head and users
  may still expect 9600 from it — mitigated by explicit documentation rather than a silent absence.
- Neutral: no code or persisted change; this ADR governs claims and procedure.

## Revisit if

The measurement is done — at which point this ADR's status changes to reflect the recorded outcome, and the
roadmap's and `README.md`'s claims are updated to match it. Until then, any statement that 9600 works over
Icom network audio is unsupported.
