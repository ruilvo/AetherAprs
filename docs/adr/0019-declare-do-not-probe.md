<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0019: Declare, do not probe — no channel capability detection

## Status

Accepted — 2026-11-29

## Context

ADR-0017 refuses a mode when the *sample rate* is too low. That is a checkable device fact. The harder
question is whether the app should also try to determine whether the *analogue path* can carry a given
mode — whether a phone's speaker/microphone chain, a headset, or a network audio stream has enough
bandwidth and enough freedom from processing (AGC, noise suppression, echo cancellation) to carry
9600-baud baseband.

It is tempting to try. A short probe could transmit a known pattern, measure the received spectrum, and
gate the UI on the result. Attractive because it would prevent the single most likely disappointing
experience in this roadmap: an operator selecting 9600, watching it fail, and concluding the app is broken.

It is also a bad idea, for reasons that are demonstrable rather than aesthetic:

1. **The path is not stationary.** Android's audio chain changes with route (speaker, headset, USB, SCO),
   with `AudioManager` mode (the existing `PttService` sets `Mode.InCommunication` and
   `SpeakerphoneOn = true` when keying), with effects the OS may attach, and with the radio's own settings.
   A probe measures one configuration and is then wrong for the next.
2. **The probe itself perturbs the path.** Transmitting a broadband probe through a phone's speaker is an
   audible event, and on a radio it is an on-air emission — the app would be putting noise on a shared
   channel to decide whether it is allowed to put traffic there.
3. **The measurement is not conclusive.** A probe can show that high frequencies arrive; it cannot show
   that they arrive with the phase linearity and timing stability the descrambler and timing loop need.
   Phase is the hard part at 9600 baud, and it is the part a spectral probe does not measure.
4. **The failure mode it prevents is not silent.** The decoder already has visible symptoms: frame errors,
   `DroppedBlocks`, and — with FX.25 and the statistics of ADR-0005 — a readable error picture. An operator
   who can see "not decoding, 90% frame errors" needs no probe; one who sees "mode unavailable" has been
   denied a configuration that might have worked.
5. **It cannot be tested.** A capability detector whose output depends on the device's audio chain is
   untestable in CI and unverifiable in review. Every other decision in this roadmap is backed by a test or
   a measurement; this one could only be backed by opinion.

## Decision

**The app declares what it implements and refuses only what it can prove is impossible. It does not
measure the analogue channel.**

Rules:

1. **Refusals are limited to provable device facts**: a mode's `MinimumSampleRate` against the device's
   advertised or negotiated rate (ADR-0017), and the absence of a device at all. Nothing else gates a mode.
2. **Everything else is declared, not detected.** The mode dropdown offers what the device rate permits;
   a localized note beside each mode states what the audio path must provide (for 9600: "needs a wideband
   audio path — a USB or line interface; a phone speaker and microphone cannot carry it"). The operator is
   informed, not nannied.
3. **Failures must be diagnosable.** This is the obligation the refusal above creates: `ModemStatistics`
   reports frames decoded, FCS rejections, corrected FX.25 bytes, timing error, carrier offset, dropped
   blocks, negotiated rate and channels. The port detail page renders them. A failed 9600 attempt shows why.
4. **No transmit-based probing, ever.** No mode selection may put a signal on the air or through a speaker
   to decide whether it is allowed.
5. **The defaults carry the recommendation.** The default mode is `Bell202_1200`; the modes that need
   unusual hardware are not offered as "recommended".
6. **Documentation is part of the contract.** `README.md`'s port table states each mode's physical
   requirement. Docs that let a user believe a phone alone can do 9600 would be the failure this ADR is
   designed to prevent — and the app cannot prevent it, so the docs must.
7. **Statistics, not scores.** No "signal quality 73%" invented number. Only measured quantities with units.

## Alternatives considered

- **A probe on first use of a mode.** Rejected above: non-stationary path, on-air emission, measures
  amplitude rather than phase, untestable.
- **A one-time estimate from the device class** (e.g. "all `Type.BuiltinSpeaker` devices are voice-band").
  Tempting and mostly true. Rejected as a *gate* because it would forbid a configuration that works on some
  devices; retained only as the explanatory note in rule 2, where being approximately right is fine.
- **Silently degrade** (attempt 9600, quietly fall back to 1200 on failure). Rejected: it hides a real
  mismatch and makes the operator's mode choice meaningless. The operator's choice is honoured or an error
  is shown.
- **Refuse 9600 on all devices without a wideband marker.** Requires a device classification the platform
  does not provide, so it would mean guessing. Rejected for the same reason as the gate above.
- **Offer only modes verified on the current device by a shipped test suite.** Requires hardware in the
  loop and produces a per-device allowlist nobody can maintain. Rejected.

## Consequences

- Positive: no untestable component; every gate in the app is backed by a fact or a test.
- Positive: an operator with good hardware is never prevented from using it by a conservative detector.
- Positive: the obligation to make failures diagnosable improves the whole product, not just 9600 — the
  statistics serve every mode.
- Negative: the first 9600 attempt over a phone speaker will fail and look like a bug until the operator
  reads the note. This is the deliberate cost, mitigated by the note, the defaults and `README.md`.
- Negative: support load shifts from "the app won't let me" to "the app lets me and it doesn't work" —
  which is only acceptable because the statistics make the answer available without a conversation.
- Neutral: no persisted change.

## Revisit if

A reliable, testable, receive-only method appears for characterising an audio path's usable bandwidth —
for example if the Icom session can report the radio's own audio filter width (a fact, not a probe). That
would be a *device descriptor* improvement, not a return to probing, and it would be worth its own ADR.
