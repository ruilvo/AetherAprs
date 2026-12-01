<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0021: Icom control core with per-model descriptors

## Status

Accepted — 2026-11-29

## Context

The IC-705's network protocol is not published as a specification. It is implemented in Icom's own RS-BA1
software and reverse-engineered by the community — wfview is the best-known open implementation. What is
known in outline:

- A UDP control channel (conventionally port 50001) carrying login/authentication and command messages,
  with a fixed 16-byte message header and packed parameters.
- A UDP serial channel (50002) carrying CI-V frames tunnelled to the radio's serial port.
- A UDP audio channel (50003) carrying compressed audio in both directions.
- A civilised level of discovery via UDP broadcast.
- Newer firmware uses a token-based handshake (ADR-0022) while older versions and some software use a
  legacy `0x80` login packet.

The important property is not any single message format but that **the protocol's shape varies by model and
by firmware generation**: which CI-V sub-addresses exist, whether a scope stream is available, how audio is
framed, which commands are accepted, which power levels, which modes. A 705, a 7300, a 9700 and a 7610 have
different capabilities behind a similar envelope.

If those differences are expressed as conditionals in the control core, the core becomes an
unmaintainable collage of model checks — and untestable, because CI can only run the one model whose
behaviour it knows.

## Decision

**A model-agnostic control core driven by a per-model descriptor table. Ship the IC-705 descriptor first.**

Layering:

```
IcomSettings ──► IcomSession (owned by port)
                    ├── IIcomTransport        (net | usb)   — bytes in, bytes out, framing handled here
                    ├── IcomCivCodec          (shared)       — CI-V frame encode/decode, addresses, BCD
                    ├── IcomControlCore       (shared)       — state machine, handshake, keepalive, commands
                    ├── IcomAudioJitterBuffer (shared)       — network audio in/out
                    └── IcomModelDescriptor   (per model)    — quirks, addresses, audio formats, defaults
```

Descriptor contents (a record in a catalog, no behaviour beyond data plus small decoding hints):

- **Model identity**: name, CI-V address range, the "model id" bytes the radio reports.
- **Audio**: accepted sample rates and channel counts, format/negotiation notes, expected latency range.
- **Capabilities**: whether the scope stream exists, whether transmit power is settable, which modes the
  radio accepts, whether dual watch exists.
- **Quirks**: a small, explicitly named set of deviations (e.g. "this model requires the CI-V address byte
  in a particular position", "this model rejects the audio-open command until the control channel is
  fully established"). Each quirk is a named flag, never a raw "if model == X" in the core.
- **Defaults**: TX delay hints (ADR-0012's `PttTimingHint`), keepalive interval, retry counts.

Rules:

1. **The core never names a model.** Enforced by a source-text test in the style of the architecture suite:
   no model name string may appear in `Services/Icom/` or `Transports/Icom/` outside the descriptor catalog.
   This is the single most important structural rule in M6 — it is what prevents the drift.
2. **Adding a radio is a catalog row plus a test that loads it.** If a new model needs behaviour that
   quirk flags cannot express, that is the signal that the core's abstraction is wrong, and the fix is in
   the core (with an ADR), not in a special case.
3. **The descriptor is data, not a strategy object.** No `virtual` methods, no model subclasses. Data plus
   named flags keeps the quirks countable and reviewable; subclassing hides them.
4. **The session owns the state machine**: Disconnected → Authenticating → Establishing → Ready → Keyed →
   Ready → … → Closing. States are explicit (Stateless is already a dependency in
   `Directory.Packages.props` and is used elsewhere in the services layer — reuse it rather than hand-rolling
   transitions, if it fits; otherwise a small explicit switch, not an implicit one).
5. **Everything is observed through one statistics record** (`IcomSessionStatistics`): round-trip latency,
   control loss count, audio buffer depth, jitter-buffer underruns, keepalive failures, current state. This
   is what makes a network session diagnosable and what the acceptance criteria assert against.
6. **Protocol knowledge is documented as it is learned.** M6 needs a running notebook of measured facts
   (message bytes, responses from the actual radio, firmware version) because the "specification" is
   inference. That notebook is a `docs/adr/` companion document, and it is not optional: without it, the
   next maintainer re-derives everything from a packet capture.
7. **Timeouts everywhere.** No unbounded wait on a socket, a handshake or a CI-V reply. Every wait has a
   named timeout constant and a typed failure.

## Alternatives considered

- **Hard-code the IC-705.** Smallest M6, and it is the radio in hand. Rejected: the abstraction cost is
  small if paid now (a descriptor table with one row) and large if paid later (retrofitting descriptors
  through a core that has grown model conditionals).
- **Subclass per model (`IcomIc705Session : IcomSession`).** OO-natural. Rejected: quirks become invisible
  in inheritance chains, and every subclass must be reviewed to know what differs.
- **A configuration file of model quirks.** Right shape, wrong medium — it would be unvalidated data loaded
  at runtime, untestable without the file, and impossible to review. Rejected in favour of a compiled
  catalog, which the compiler and tests can check exhaustively.
- **Use a third-party library for the Icom protocol.** Searched for; none exists for .NET/Android that is
  maintained and licensed compatibly. Anything found would also be a reverse-engineered implementation with
  the same uncertainties, plus a dependency. Rejected, and recorded because it is the obvious first
  question.
- **Decompress/re-encode audio ourselves instead of matching the radio's format.** The radio dictates the
  format. Rejected.
- **Implement only the control channel and leave audio out.** It would give a remote head with no decode —
  a genuinely useful fallback if audio proves impossible (ADR-0026's falsification path), but not the goal.

## Consequences

- Positive: the core is testable against a mock radio with no hardware, and the descriptor table makes
  per-model behaviour a reviewable, countable thing.
- Positive: adding the 7300/9700/7610 later is a catalog row — provided someone can test on those radios,
  which is a resource question, not a design one.
- Positive: the "no model names in the core" source-text test gives the same kind of structural guarantee
  the architecture suite already provides for layering.
- Negative: a descriptor that is one row deep is speculative generality, and it is a real cost — the
  abstraction must be honest about how little it knows. Mitigation: descriptor fields that turn out to be
  never-varied are removed in review rather than kept "for symmetry".
- Negative: the protocol notebook is a maintenance obligation. Without it, this ADR's own context is the
  only record, which is insufficient for byte-level facts.
- Negative: reverse engineering means estimated effort is genuinely unknown. This is the highest-variance
  milestone in the roadmap and should be treated as such when planning.
- Neutral: audio compression details are pushed into the descriptor and the jitter buffer, so the core's
  command layer does not need them.

## Revisit if

A second Icom model is tested and the descriptor cannot express its differences without a new quirk flag for
each one — that pattern means the core's abstraction is too thin, and this ADR is superseded by a richer
layering (for example a per-generation protocol variant rather than per-model quirks).
