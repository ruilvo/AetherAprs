<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0017: Minimum sample rate per mode

## Status

Accepted — 2026-11-29

## Context

Both Android audio implementations hardcode `SampleRate => 44100`. Tests use 48000. Once devices are
selectable (ADR-0008, ADR-0010), ports will run at whatever rate the device and the profile agree on, and
different modes need very different bandwidths:

- **Bell 202 1200**: tones at 1200 and 2200 Hz, with modulation sidebands extending roughly ±1800 Hz
  around them. Useful content up to ~4 kHz. 8 kHz sampling (4 kHz Nyquist) is marginal; 44100 or 48000
  is comfortable.
- **HF 300**: tones at 1600/1800 Hz with 200 Hz shift, content confined to roughly 1400–2000 Hz. 8 kHz is
  entirely comfortable.
- **G3RUH 9600**: baseband FSK with ±4800 Hz deviation, so the occupied band is roughly 0–9600 Hz
  (dominant energy well below that, but the components that carry the transition timing extend high).
  Nyquist then demands at least 19200 Hz sampling; in practice the front end's own filtering and the
  need for margin over symbol rate put the floor much higher.

So the floor is a per-mode fact, and the question is what the app does when the device cannot meet it.

Three options: refuse the mode, allow it with a warning, or attempt it and let it fail.

Edit made while implementing this decision (T-020). `ModemProfile.MinimumSampleRate` and the three
catalog values in the table above landed with the capability query (ADR-0005), one milestone before the
two enforcement points. The field exists and is reported; refusing to save or start a mode below its
floor is still M2's work, so this decision is implemented in two steps.

## Decision

**`MinimumSampleRate` is a required field of `ModemProfile` (ADR-0007), and a port refuses to save or
start a mode whose floor the selected device cannot meet.**

Values:

| Mode | `MinimumSampleRate` | Rationale |
|---|---|---|
| `Bell202_1200` | 8000 | 4 kHz Nyquist clears the tones; below this is not a real audio device |
| `Hf300` | 8000 | Content is inside 2 kHz |
| `G3Ruh_9600` | 44100 | Comfortable margin over the 9600 baud symbol rate and the ±4800 Hz deviation |

Rules:

1. **The floor is enforced at the two places it matters: settings save and port start.** Save-time
   enforcement prevents an operator from configuring something that cannot run; start-time enforcement
   catches a device that changed or disappeared between configuration and use. Both produce the same
   localized message shape, naming the mode, the required rate and the rate the device reported.
2. **The message is not a silent revert.** The mode selection stays as the operator set it, the port
   shows an error state, and the message explains what to change. Silently switching the mode back to
   `Bell202_1200` would be a data-loss bug that looks like a UI quirk.
3. **44100 is the 9600 floor, not 48000.** 48000 is preferred when a device offers it and is requested
   first, but refusing 44100 would exclude devices that can in fact carry the signal. The floor is a
   *refusal* threshold, not a preference.
4. **8 kHz is the floor for the narrow modes, not a preference.** Some devices offer 8 kHz for telephony;
   AFSK at 1200 baud is marginal there because of the 2200 Hz tone's sidebands, so 44100/48000 is
   preferred when advertised. The floor exists so a genuinely incapable device is refused, not so a
   marginal one is endorsed.
5. **The floor is checked against the device's advertised rates when it advertises any, and against the
   rate the session actually bound otherwise.** Where a device advertises nothing (some USB interfaces do
   not populate `GetSampleRates()`), the port attempts the preferred rate and uses the negotiated rate for
   capability reporting after start.
6. **No resampling, ever** (ADR-0008, ADR-0010). A port that cannot get its rate fails. This is what makes
   the floor meaningful.
7. **`ModemCapabilities.MinimumSampleRate`** (ADR-0005) reports the floor for the currently selected mode,
   so the UI can filter the mode dropdown by device before the operator ever selects something invalid.

## Alternatives considered

- **Allow any mode and warn.** Friendlier, and consistent with ADR-0019's "declare, do not probe". Rejected
  as a different question: ADR-0019 refuses to *measure whether the channel can carry the signal*, because
  that is unknowable. It does not refuse to enforce a *documented minimum sample rate*, because that is a
  concrete, checkable device fact. Confusing the two would make the app both overconfident and unhelpful.
- **Require 48000 for 9600.** Safer, and excludes real devices that do 44100 perfectly well. Rejected.
- **No floor; let the decoder fail visibly.** Consistent with "let the physics decide". Rejected because
  the failure is not educational: a 22050 Hz device cannot represent 9600-baud baseband at all, so the
  result is guaranteed garbage rather than a marginal decode. Refusing is honest; attempting is theatre.
- **Resample up.** Would let any device "support" 9600 while inventing information that is not there.
  Rejected emphatically.
- **A single global minimum for all modes.** Simplest, and would either refuse HF on a telephony-rate
  device unnecessarily or admit 9600 on one. Rejected.

## Consequences

- Positive: impossible configurations are caught at configuration time with a specific message, instead of
  at decode time as gibberish.
- Positive: the floor is data, so a future mode adds a number to a catalog row.
- Positive: capability reporting and validation share one source of truth.
- Negative: the settings page needs the device's advertised rates before the operator has started anything,
  which means the catalog must be enumerable without an open session. It is (ADR-0010).
- Negative: a device that advertises rates it cannot actually honour will pass validation and fail at
  start. Unavoidable; the start-time error message is the mitigation.
- Neutral: 44100 remains the default preferred rate, matching the hardcoded value it replaces, so existing
  behaviour is unchanged.

## Revisit if

Real measurement shows 44100 is not enough for G3RUH in practice (in which case the floor rises to 48000
and M5's acceptance criteria change), or shows 8 kHz works fine for Bell 202 on a particular device class
(in which case a lower floor may be offered for receive-only use). Both need recorded measurements.
