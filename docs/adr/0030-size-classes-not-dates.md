<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0030: Size classes and falsification, not dates

## Status

Accepted — 2026-11-29

## Context

The roadmap covers seven milestones. Some are well understood (parameterising the DSP, adding a Reed–Solomon
codec); one is a reverse-engineering project against an undocumented protocol on Android (

session). Estimate confidence therefore varies by more than an order of magnitude across the plan.

There is a second problem specific to a roadmap of this kind: it can quietly become an advertisement. Once
written, a roadmap tends to be read as a promise — "we will support 9600", "we will support the IC-705 over
Wi-Fi" — and the conditions under which those claims would be withdrawn are usually lost. That is how
projects ship half-working features labelled "experimental" and how maintainers end up defending a document
instead of a product.

Two mechanisms address this: how effort is expressed, and how reversibility is recorded.

## Decision

**Express effort as relative size classes, never as calendar dates, and require a falsification note for every
milestone.**

Size classes, defined by blast radius rather than by a time estimate:

| Class | Meaning |
|---|---|
| S | One or two files, no persisted change, no new dependency, verifiable in unit tests |
| M | A subsystem, possibly one persisted change, existing behaviour provably unchanged elsewhere |
| L | Several subsystems, a persisted change, a new DSP component, and acceptance criteria that could fail |
| XL | Cross-cutting: composition root, platform layer, persisted schema, and either a new protocol or a new hardware path |

Rules:

1. **No dates, no week estimates.** They are wrong within two milestones and, once wrong, undermine every
   other claim in the document. Size classes plus dependencies let a reader who works on the project reason
   about scheduling; they do not pretend to know.
2. **Every milestone has a falsification note**: the observation that would cause the feature to be withdrawn,
   reshaped or reordered. It is written *before* the work, in the milestone, not retrofitted.
3. **A falsification note names a trigger and a response**, not a general risk. "If acceptance fails, we will
   investigate" is not one; "if loopback cannot meet 15 dB, the sample-rate floor is wrong and the milestone
   does not ship" is.
4. **Withdrawal is a legitimate outcome.** A milestone whose falsification note triggers is not a failure; a
   milestone shipped on a triggered note is.
5. **The risk register in the roadmap is a summary, not a substitute.** Each milestone's own note is
   authoritative for that milestone.
6. **ADRs carry the same discipline** via their "Revisit if" section, so a decision records its own
   expiry condition alongside its reasoning.

## Alternatives considered

- **Calendar estimates ("Q2 2027").** What most roadmaps do, and genuinely useful to a stakeholder. Rejected
  because the Icom milestone's effort is unknowable — a reverse-engineered protocol can be two weeks or two
  months depending on what the handshake does — and a single wildly wrong estimate discredits the rest.
- **Story points or t-shirt sizes without blast radius.** Sizes here are defined by structural impact rather
  than perceived effort, which makes them reviewable: a reader can check whether a milestone really touches
  one file or ten.
- **No estimates at all.** Leaves the reader unable to compare milestones. Rejected; size classes are cheap
  and honest.
- **A single consolidated risk section only.** Easier to write, and it separates the risk from the work it
  threatens, which is exactly where it gets ignored. Rejected in favour of per-milestone notes plus a summary
  register.
- **Confidence percentages per milestone.** Invented precision. Rejected.

## Consequences

- Positive: nothing in the document decays with time except the facts, which are dated.
- Positive: each milestone can be abandoned on evidence without the roadmap being "wrong" — the abandonment
  was planned for.
- Positive: size classes define blast radius, which is the thing a reviewer actually needs to know before
  approving a change.
- Negative: a reader wanting a schedule gets a dependency graph and relative sizes instead. That is the
  deliberate trade.
- Negative: falsification notes take thought and can be written lazily ("if it doesn't work") — the rule that
  they must name a trigger and a response exists to prevent that, and review should reject vague ones.
- Negative: the roadmap now contains claims that may need updating when a note triggers, and stale claims are
  worse than none. The definition of done (roadmap section 10) requires reviewing the notes at each milestone
  close.
- Neutral: no code or persisted impact.

## Revisit if

The project acquires a stakeholder who needs a schedule, at which point dates are negotiated outside this
document rather than written into it — the size classes and dependency graph are the inputs to that
conversation, and keeping them separate from the negotiation keeps this document stable.
