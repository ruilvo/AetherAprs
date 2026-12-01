<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0022: Icom token authentication first, legacy login deferred

## Status

Accepted — 2026-11-29

## Context

Icom's network control has two authentication generations in the wild:

**Legacy login.** A login packet with `0x80` as the message type, carrying the username and password packed
into fixed 16-byte fields (NUL-padded and truncated), followed by a "capabilities/conninfo" exchange. Older
firmware and the original RS-BA1 generation use it. It is simpler, well represented in older community
implementations, and its fields are byte-positional.

**Token authentication.** A newer handshake where the client first requests a token, receives a
client/server token pair, and then presents a derived token in subsequent messages. The derivation is a
one-way function over the tokens and the credentials. Current Icom firmware and current wfview builds use
it. It is more work and its details are the part most often described as "read the source".

Practically, which one a radio requires depends on firmware version, not on model: an IC-705 on recent
firmware will use the token path. Since the target hardware is a current IC-705, token auth is the path
with the highest probability of working.

Building both now doubles the handshake work and the test surface for a path that may never be needed. Not
documenting the legacy path at all, however, would leave a maintainer blind when a user reports an older
radio.

## Decision

**Implement token authentication as the primary and only handshake in M6. Document the legacy `0x80` login
as low-priority future work, with its field layout, so adding it later is mechanical.**

Rules:

1. **`IIcomHandshake` is the seam.** The session depends on an abstraction that produces an authenticated
   session state; the token implementation is the only one shipped. Adding legacy login is a second
   implementation plus a descriptor/selection rule, not a change to the core.
2. **Selection is by configuration, defaulting to token.** The link settings carry an
   `IcomAuthenticationMode` with values `Token` (default) and `Legacy` (not yet available, shown disabled
   with a note). An enum with a disabled value is more honest than a hidden feature.
3. **The credential derivation is implemented once, in one type, with test vectors.** Whatever the
   derivation is, it is isolated (`IcomTokenHandshake`) and covered by tests using vectors captured from a
   real handshake or from a documented implementation. It must not be spread through the session.
4. **Failure is typed and specific.** Wrong username, wrong password, unsupported auth generation, and
   protocol mismatch are four distinct results with four localized messages. "Connection failed" is
   unacceptable — the operator cannot act on it.
5. **No credential logging, ever.** The session logs handshake *outcomes* and message *types/lengths* only,
   never the credentials, the tokens, or the derived value. This is `AGENTS.md`'s rule, restated here because
   a handshake is precisely where it is easiest to violate.
6. **The legacy layout is recorded in the protocol notebook** (ADR-0021's companion doc): message type
   `0x80`, the 16-byte username and password fields with padding and truncation rules, the conninfo
   exchange. Written down while the research is fresh, so the future implementation does not begin from
   scratch.
7. **Firmware is reported.** `IcomSessionStatistics` includes the radio's reported firmware/version string
   when available, because "it doesn't connect" is unanswerable without it.

## Alternatives considered

- **Implement both now with negotiation.** Safest for compatibility across old and new radios, and the
  largest M6. Rejected for now because the target radios are current, and because a second handshake would
  be written against the same uncertainty as the first — doubling the risk of guessing wrong rather than
  halving it.
- **Legacy only.** Simpler and better documented publicly. Rejected because current firmware likely
  requires token auth, which would make the feature not work on the radio in hand — the worst outcome.
- **Try token, fall back to legacy automatically.** Superficially attractive and it means not knowing which
  path a user is on. Rejected: the fallback doubles shipped code and turns an authentication failure into a
  two-attempt guess, obscuring the real error. The typed failure plus a documented future path is clearer.
- **Ask the operator which auth generation to use.** Puts reverse-engineered vocabulary in the UI for a
  question the operator cannot answer. Rejected; the enum exists for the future, not as a task for users.
- **Use RS-BA1 itself as a bridge.** Requires Icom's software on a PC; excludes exactly the field use case
  the feature is for. Rejected (this is also rejected as the overall integration approach in the roadmap).

## Consequences

- Positive: M6's handshake work is halved and focused on the path most likely to work.
- Positive: `IIcomHandshake` keeps the door open with no refactoring cost.
- Positive: typed failures make authentication problems diagnosable without a packet capture.
- Negative: an operator with older firmware cannot connect at all. This is a real limitation and must be in
  `README.md` ("supported on current firmware; older authentication is not implemented").
- Negative: the token derivation is the single riskiest piece of M6 — an incorrect derivation produces a
  handshake that fails in a way indistinguishable from a wrong password. Mitigation: `IcomTokenHandshake` is
  isolated, tested against vectors, and the first hardware session's exchange is captured to the notebook
  (with credentials redacted).
- Negative: documenting a path not implemented is documentation debt by definition. Accepted: the
  alternative is losing the research.
- Neutral: no persisted change beyond the `IcomAuthenticationMode` value.

## Revisit if

A user reports a radio that requires legacy login, or measurement shows current firmware accepts legacy
login as well — in which case implementing it is a second `IIcomHandshake` and an ADR recording the
selection rule, as planned here.
