<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0016: Numeric offset and two-axis tuning indicator

## Status

Accepted — 2026-11-29

## Context

A 300-baud HF link only decodes when the receiver is tuned close enough. ADR-0004 estimates the carrier
offset and ADR-0015 makes the discriminator's soft value directly interpretable in hertz. Without a UI,
that information is invisible and the operator's only tool is trial and error — which on HF, where the
signal may be weak and intermittent, is close to unusable.

The temptation is to build a waterfall. A spectrum view is the obvious "proper" answer and it would also
serve the IC-705's scope stream later. The question is whether it belongs here.

Arguments against a waterfall in M4: it needs an FFT with a chosen window and overlap, a rendering
surface with per-column updates, a colour map that survives both light and dark themes, its own
performance budget (it competes with the decoder for CPU on the same DSP worker or needs its own), and a
new class of tests. It is a project, not a feature, and none of it is needed to answer "which way do I
turn the dial".

Arguments for something: an operator aligning a receiver needs to know (a) is there a signal, (b) am I
mark-heavy or space-heavy, (c) how far off frequency am I, (d) is the decoder locking.

Those four questions have a cheaper answer than a spectrum.

## Decision

A **numeric offset readout plus a two-axis mark/space tuning indicator**, not a waterfall.

Components, all fed by data the DSP layer already produces:

1. **Numeric carrier offset.** `ModemStatistics.CarrierOffsetHz` rendered with a sign and one decimal
   place, plus the effective tone pair, so the operator sees `+38.4 Hz` and `1200 / 2200 Hz` without
   arithmetic. Unit and sign are localized; the number is not.
2. **Two-axis indicator.** A crosshair: horizontal axis is the balance of mark versus space energy
   (the soft value from ADR-0003 or ADR-0015), vertical axis is timing margin (`TimingError` from
   ADR-0002, mapped so that centred is good). The operator's actionable response — "tune slightly
   down", "you are at the edge of the eye" — is legible from the crosshair's position without knowing
   what either axis is called.
3. **Lock state.** `TuningLocked` plus `Fx25CorrectedBytes` (ADR-0013) as a small status line: decoding
   cleanly / decoding with corrections / not locked. This distinguishes "tuned but noisy" from "not
   tuned", which the crosshair alone cannot.
4. **A tuning aid tone.** Optional, off by default: the port can emit a short mark tone on request so the
   operator can find the signal by ear while watching the indicator. It is a transmit action and therefore
   goes through `IPortTransmitPolicy` and the keyer (ADR-0012) like any other — no separate code path.
5. **Update rate is decimated.** The indicator updates at ~10 Hz from a snapshot the DSP worker publishes,
   not per sample. It must not compete with decoding, and a human cannot read 44100 updates per second.
6. **No new DSP.** Every value rendered already exists in `ModemStatistics`. If the indicator needs a
   value that does not exist, the fix is in the DSP layer, not the view.
7. **The indicator is a port-detail component, not a page.** It appears on the port detail view for
   soundcard ports whose mode is `Hf300` (and for any mode, since the offset readout is useful for 1200
   too, but the crosshair is only meaningful for the discriminator's Hz-scale output).
8. **Localization.** All labels via `{loc:Loc Key}` in AXAML; the crosshair needs an accessible
   alternative (a localized text summary of the state) for screen readers, since a graphic alone is
   inaccessible. This is a new string per state, in all eight resource files.

## Alternatives considered

- **Full spectrum/waterfall view.** The better long-term answer and the wrong one for M4 — it is a
  rendering project that answers no question the indicator does not, and it would delay HF. Recorded as
  out of scope (roadmap section 6), to be revisited alongside the Icom scope stream, which is the feature
  that would actually justify it.
- **Numeric offset only.** Cheapest, and genuinely useful. Rejected as insufficient: on a fading HF
  channel the numbers jump, and a human reads the crosshair's *position* far faster than a stream of
  digits. The crosshair is the difference between "the app reports data" and "the operator can tune".
- **A bar-graph tuning meter (single axis).** Simpler, and the classic radio answer. Rejected because it
  cannot show timing margin, so it cannot distinguish "off frequency" from "right frequency, wrong clock"
  — two problems with different fixes.
- **Colour-only indication (green/red).** Inaccessible and lossy. Rejected; status is text plus shape.
- **Auto-tune: let the app steer the radio's frequency.** Requires control of the radio, which for
  soundcard ports does not exist. For the Icom port it becomes possible and is a reasonable future
  feature, but it must not be assumed here.

## Consequences

- Positive: HF becomes usable by an operator who does not already know how to align a receiver — which is
  most phone users.
- Positive: no new DSP, no new rendering architecture, no FFT; the component is a view over a record.
- Positive: the same values serve diagnostics, so a support report can say "offset +90 Hz, timing error
  0.4 bit" instead of "it doesn't work".
- Negative: the crosshair's axes need explaining, and an unexplained crosshair is worse than a number.
  Mitigated by a one-line localized caption and by the accessible text alternative doing double duty.
- Negative: an indicator that updates 10 times a second on a fading signal may look erratic and invite
  false conclusions. Mitigated by the status line being the authoritative summary.
- Negative: the optional tuning tone is a transmit action in a UI that is otherwise receive-only, which
  means the port must be TX-capable and the operator must accept an on-air emission. It stays off by
  default for that reason.
- Neutral: the port detail page grows; `HomePage.axaml` bindings that tests assert on are not touched.

## Revisit if

Operators report that the crosshair is not enough to find a weak signal — the likely trigger for a real
spectrum view, which would then be justified by evidence rather than by preference. Equally, if the Icom
port lands with scope data available, a spectrum view becomes nearly free and this ADR's refusal loses
its main argument.
