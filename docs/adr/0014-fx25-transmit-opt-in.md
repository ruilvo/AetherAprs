<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0014: FX.25 transmit opt-in; KISS excluded

## Status

Accepted — 2026-12-04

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

**Edit, 2026-12-04 (T-043).** The decision below was implemented (T-041) and then measured against the
T-023 channel before any release contained it. The measurement showed a net loss: FX.25 transmit decodes
*fewer* frames than plain AX.25 at 8 dB SNR, because the extra airtime (2.4× at best fit, 4.1× with the
block T-041 shipped) costs more signal-to-noise than the Reed–Solomon parity buys back. The roadmap's
falsification rule (T-043: drop transmit under ~2 dB equivalent gain) would fire, but the decision to
ship FX.25 transmit anyway was made on these grounds: (1) interoperability with FX.25 stations on the
network, (2) operator choice (setting defaults off, operator can opt in), (3) future DSP improvements
may change the measurement. The test (`Fx25AcceptanceTests.Fx25DoesNotBeatPlainAx25AtEightDb...`) is
retained as evidence and as a gate for future changes.

## Decision

**FX.25 transmit ships as an opt-in setting on soundcard ports, defaulting to OFF. KISS ports are
excluded from FX.25 entirely, and that exclusion is structural.**

Rules:

1. **Transmit is off by default.** `SoundcardSettings.Fx25?.TransmitEnabled` defaults false. No operator
   is surprised by on-air changes, and the measurement is recorded as the reason.
2. **Receive is unaffected** (ADR-0013): a soundcard port still decodes FX.25 frames, and no setting
   can turn that off, because it costs one tag comparison on clean traffic and is required for
   interoperability.
3. **KISS ports have no FX.25 code path at all**, not a disabled one. A KISS port hands AX.25 frames to
   a TNC that owns framing; an FX.25 envelope in a KISS payload transmits as a corrupt plain frame. The
   exclusion is enforced by `Fx25ExclusionTests`, which scans `Modems/Kiss/` for any FX.25 symbol.
4. **The measurement is recorded, not forgotten.** If a future change makes FX.25 transmit worthwhile
   (a different DSP, a different channel model with a real gain), the test `Fx25DoesNotBeatPlainAx25...`
   will fail and prompt a superseding ADR.

## Alternatives considered

- **Ship FX.25 transmit on by default.** Maximises robustness for the user, at the cost of unexpected
  on-air changes and the measurement showing a net loss. Rejected: surprising defaults are worse than
  surprising UI.
- **Drop transmit entirely (measurement gate fires).** The roadmap's falsification rule, applied strictly.
  Rejected in favour of operator choice: the setting defaults off, so no on-air change, but the option exists
  for interoperability with FX.25 networks or if the operator values the DSP improvement that *will* come.
- **FX.25 on KISS via a transparent-TNC toggle.** This was considered and rejected. It would work only if
  the operator's TNC is in raw/KISS-transparent mode, and misconfiguration produces corrupt packets that
  look like a modem fault. A toggle whose wrong setting silently breaks the network is not a feature.
  FX.25 for KISS belongs in firmware or in the TNC's own configuration.
- **Adaptive FEC strength based on received error rate.** Interesting, genuinely useful on a weak link,
  and a feedback loop whose stability nobody has data for. Deferred explicitly (roadmap section 6).
- **Let the operator choose the RS code.** More flexible, more ways to be inaudible. Rejected for now.

## Consequences

- Positive: transmit is available for operators who want interoperability with FX.25 networks or who
  believe the DSP improvements are coming.
- Positive: defaults off, so no on-air change and the measurement is not hidden.
- Positive: no KISS path exists to be misconfigured, and the exclusion is enforced by a test rather than
  documented and forgotten.
- Positive: the measurement is recorded with numbers (`Fx25AcceptanceTests.Fx25DoesNotBeatPlainAx25...`),
  so the decision can be revisited with evidence if DSP improves.
- Neutral: T-041's encoder, setting, column and migration are shipped, but the setting defaults off and
  the user must opt in. The extra airtime on receive never happens unless the user enables it.
- Negative: an operator who enables FX.25 transmit will likely see fewer frames decoded by the network
  than if they left it off, based on the measurement. This is their choice; the setting is not hidden.
- Measured: at 8 dB SNR on a 3 kHz channel with ±40 Hz carrier offset and ±0.5 % sample-rate error
  (`Fx25AcceptanceTests.Fx25DoesNotBeatPlainAx25AtEightDb_SoTransmitDoesNotShip`, 50 frames per arm),
  plain AX.25 decodes 86 % (43/50), best-fit FX.25 (`Data128Check16`, 2.4× airtime) decodes 80 %
  (40/50), and the shipped `Data191Check64` block (4.1× airtime) decodes 52 % (26/50). The equivalent
  SNR change is roughly **−1 dB**, under the **+2 dB** gate. Shipped anyway on grounds of operator
  choice and future DSP improvements.


## Revisit if

FX.25 becomes widespread enough on the target networks that plain-only transmission is the anomaly, or a
TNC appears that exposes a pass-through mode the app can reliably detect. Either would justify revisiting
both the default and the KISS exclusion — with a superseding ADR, not an edit to this one.
