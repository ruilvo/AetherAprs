<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0001: Adopt MADR-format ADRs in `docs/adr/`

## Status

Accepted — 2026-11-29

## Context

The repository has no `docs/` tree and no recorded architectural decisions. The only written
constraints are `AGENTS.md` (operational rules), `README.md` (shipped behaviour) and the architecture
suite in `AetherAprs.Tests/Architecture/`, which encodes some decisions as executable tests. Decisions
that are not in one of those three places are not recorded anywhere: why the modem uses a fixed sample
grid, why audio is a process-wide singleton, why ports are polymorphic by `TypeSettings`.

The next phase adds seven milestones and four new persisted shapes. Several decisions in it are
expensive to reverse — a renamed port type, a replaced audio abstraction, a reverse-engineered radio
protocol. Those need a durable record with the alternatives that were rejected, because the code will
show *what* was chosen and never *why*.

## Decision

Record architecture decisions as individual ADR files in `docs/adr/`, numbered `NNNN-kebab-title.md`
from `0001`, using the MADR structure:

- **Status** — Proposed, Accepted, Rejected, Superseded by `NNNN`, Deprecated.
- **Context** — the forces and facts, including the evidence they rest on.
- **Decision** — what was chosen, in the present tense, as a rule.
- **Alternatives considered** — each with the reason it lost.
- **Consequences** — positive, negative and neutral, stated honestly.
- **Revisit if** — the condition that would reopen the decision.

Numbering is append-only. An ADR is never rewritten to reflect a different decision: a superseding ADR
is added and the old one's status changes. Typo corrections and added evidence are allowed in place.

`docs/ROADMAP.md` is the narrative: sequencing, per-milestone acceptance criteria, risks. ADRs hold
reasoning. Where the two disagree, the roadmap is wrong and gets fixed.

The rules above are enforced by `AetherAprs.Tests/Architecture/AdrCorpusTests.cs`, not by review
discipline, for the same reason the boundary suite asserts against the shipped source: a convention
nobody checks decays. The suite reads `docs/adr/` and `docs/ROADMAP.md` as text and fails the build on
a misnamed file, a gap or repeat in the numbering, a missing or reordered MADR section, a status
outside the vocabulary, a status without a date, a supersession naming an ADR that does not exist, a
missing REUSE header, a carriage return, a missing final newline, an index row whose title or link
disagrees with the file, an index row with no file, a stale `Decisions` count, a citation of an ADR
that does not exist, and a relative link that does not resolve. Each rule is a function of a corpus
directory, so a synthetic fixture proves it rejects the defect instead of only proving it accepts the
real tree.

## Alternatives considered

- **One `docs/ROADMAP.md` with decisions as inline sections.** Lowest ceremony, but decisions get
  edited when the roadmap is reorganised, so their history is lost. Rejected: the whole point is a
  record that survives edits.
- **A separate `docs/DESIGN.md` holding type-level design.** Attractive, but the type-level design is
  already what the code is. Duplicating it in prose creates a document that goes stale invisibly.
  Rejected; signatures stay in the code and in `AGENTS.md`, and ADRs reference them.
- **A wiki or an external tracker.** Not in the repository, not in review, not versioned with the
  code. Rejected.

## Consequences

- Positive: decisions are reviewable in the same PR as the change, and the reasoning is available to a
  maintainer with no conversation context.
- Positive: the "revisit if" field makes each decision falsifiable, which is the only defence against
  a roadmap that becomes an advertisement.
- Negative: 30 files to maintain. Mitigated by keeping each ADR short and by allowing in-place
  typo corrections.
- Neutral: the ADRs duplicate some content from `AGENTS.md`. That is intentional — `AGENTS.md` states
  rules, ADRs state why the rules exist.

## Revisit if

The ADR count grows beyond what anyone reads, or ADRs start being written after the fact to justify a
completed change. Either means the practice has become ritual and should be replaced by something
smaller.
