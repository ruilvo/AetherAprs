<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0014: FX.25 transmit opt-in; KISS excluded

## Status

Accepted — 2026-11-29

## Context

ADR-0013 makes FX.25 receive always-on and cheap. Transmit is a different question, because it changes
what goes on the air and therefore what other stations experience.

Key facts about the transmit side:

- **FX.25 is backward compatible in one direction only.** An FX.25 receiver decodes plain AX.25. A plain
  AX.25 receiver cannot decode FX.25 — for it, the frame is noise. So transmitting FX.25 to an
  infrastructure network risks reducing the number of stations that can hear you, in exchange for
  surviving noise.
- **It costs airtime.** The correlation tag plus RS parity adds roughly 10–20% to the frame length
  depending on the code. On a busy 1200-baud channel that is not free, and APRS channel occupancy is a
  shared resource. The 1200-baud APRS channel in Europe and North America is heavily loaded.
- **Digipeaters and igates are largely plain AX.25.** A frame that only FX.25-capable receivers can hear
  will not be digipeated by most of the network it was sent into.
- **KISS is a separate problem.** A KISS port hands AX.25 frames to a TNC, and the TNC owns modulation.
  If the app puts an FX.25 tag and RS parity *into* a KISS payload, the TNC transmits those bytes as part
  of an ordinary AX.25 frame, and every receiver sees a corrupt packet that fails FCS. FX.25 lives below
  KISS, inside the TNC's own modem — that is how Direwolf and other TNCs implement it. The app cannot
  reach it through KISS.

The last point is decisive for scope: FX.25 transmit is only meaningful where the app owns the modulator.

## Decision

**FX.25 transmit is opt-in per soundcard port, off by default, and is not available on KISS ports.**

Rules:

1. **`Fx25Settings` is a nested value on `SoundcardSettings`**, not a port type and not a separate port.
   It carries `TransmitMode` (currently `Plain` | `Fx25`) and nothing else that is not derived from the
   selected code. With `Plain` (the default), the emitted bit stream is identical to M2's for the same
   packet — a test asserts exactly this, because a default that changes on-air behaviour is not a default.
2. **The default is `Plain`.** Turning FX.25 on is a deliberate operator act, and the settings page states
   in one localized sentence that it helps noisy links but reduces which stations can decode you.
3. **The selected code is fixed by the app, not by the operator, for now.** One standard code is offered
   (the strongest commonly deployed one that is practical for a 2 s frame at 1200 baud). Exposing the
   code table would let an operator pick something no infrastructure station decodes. Adaptive strength
   is explicitly out of scope (roadmap section 6).
4. **A dual-transmit mode does not exist.** Sending both a plain and an FX.25 copy of every packet doubles
   channel occupancy for one packet's worth of information, which is antisocial on a shared channel. If it
   is ever wanted, it is a new ADR — and it should be, because "fixed" and "explicitly rejected" must not
   look the same in the record.
5. **KISS ports have no FX.25 setting at all**, not a disabled one. The settings page explains why in one
   sentence: "the TNC decides its own framing". This is honest and prevents an operator from hunting for
   a toggle that should not exist.
6. **Receive is unaffected by this setting** (ADR-0013): an FX.25 port always accepts plain frames.
7. **Validation is at the wrap step, not the setting.** If encoding a specific frame with the chosen code
   is impossible (the frame is too long for the block), the transmit path fails with a specific,
   localized error rather than silently sending a plain frame — silently downgrading would make the
   setting meaningless and hide a real configuration problem.

## Alternatives considered

- **Always dual-transmit.** Doubles airtime; rejected as antisocial and out of the spirit of APRS channel
  etiquette. Noted as a rejected alternative rather than an unconsidered omission, because it is the
  obvious "safest" answer.
- **Default FX.25 on.** Maximises robustness for the user, at the cost of the operator being unheard by
  the majority of the network without knowing. Rejected: surprising on-air changes are worse than
  surprising UI.
- **FX.25 on KISS via a transparent-TNC toggle.** This was considered and rejected. It would work only if
  the operator's TNC is in raw/KISS-transparent mode, and misconfiguration produces corrupt packets that
  look like a modem fault. A toggle whose wrong setting silently breaks the network is not a feature.
  FX.25 for KISS belongs in firmware or in the TNC's own configuration.
- **Adaptive FEC strength based on received error rate.** Interesting, genuinely useful on a weak link,
  and a feedback loop whose stability nobody has data for. Deferred explicitly (roadmap section 6).
- **Let the operator choose the RS code.** More flexible, more ways to be inaudible. Rejected for now.

## Consequences

- Positive: an operator on a weak link can opt into robustness with full knowledge of the trade-off.
- Positive: default behaviour is byte-identical to the previous release, which is verifiable by test and
  therefore not merely claimed.
- Positive: no KISS path exists to be misconfigured, and the UI explains rather than hides.
- Negative: the transmit path gains a branch and an encoder, and a frame-too-long failure mode that must be
  localized and tested.
- Negative: an operator who enables FX.25 and is then not digipeated has a subtle problem to diagnose. The
  settings text is the mitigation, and `README.md` repeats it.
- Neutral: no change to `KissSettings` or `IKissTransportSettings`.

## Revisit if

FX.25 becomes widespread enough on the target networks that plain-only transmission is the anomaly, or a
TNC appears that exposes a pass-through mode the app can reliably detect. Either would justify revisiting
both the default and the KISS exclusion — with a superseding ADR, not an edit to this one.
