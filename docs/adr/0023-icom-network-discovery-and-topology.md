<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0023: Icom network discovery, and one transport for LAN and WAN

## Status

Accepted — 2026-11-29

## Context

Reaching an Icom radio over the network is one mechanism with two deployment topologies. The radio listens on
the same UDP ports, speaks the same handshake and carries the same audio whether the client is on the same
subnet or across the internet. Nothing in the protocol distinguishes them, and nothing in the app should.

What actually differs between the two cases is only this:

1. **Round-trip time.** Single-digit milliseconds on a LAN; tens to a few hundred across the internet, with
   jitter. This is a latency budget, not a protocol variant.
2. **Whether discovery can work.** The radio's discovery reply is a UDP broadcast, which does not cross NAT.
   So *finding* a radio is local-only, even though *using* one is not.
3. **Exposure.** A radio reachable from the internet is exposed to it, and the protocol has no transport
   encryption. That is a fact about the operator's network, not a mode the app enters.

Discovery itself is how RS-BA1 and wfview find radios without typing addresses: broadcast on a known port,
collect replies carrying the address, name and the control/serial/audio ports. It has costs on Android — it
needs a `WifiManager.MulticastLock` to receive broadcast traffic reliably, and some access points filter
broadcast.

An earlier draft of this ADR framed WAN as a separate supported configuration with its own warnings and a
subnet-based classifier. That framing was wrong: it implies two code paths where there is one, and it invites
a "are you on LAN or WAN?" question the operator cannot answer and the app does not need to ask.

## Decision

**One network transport, latency-tolerant by design. Discovery is a local-only convenience. Exposure is a
documented fact, not a mode.**

Rules:

1. **There is no LAN/WAN distinction in the code, the settings or the port model.** `IcomNetworkLinkSettings`
   holds an address (hostname or IP) and three ports. That is the whole of it. The same port configuration
   works on a home network, a VPN, or a port-forwarded WAN connection with no change.
2. **The transport must tolerate the full latency range without a setting.** Timeouts, keepalive interval and
   retry behaviour are chosen so that a 5 ms LAN round trip and a 300 ms WAN round trip both work; the
   operator does not tune anything. If a value needs to differ between them, the value is wrong — widen it.
3. **The audio jitter buffer sizes itself from observed arrival statistics**, not from a fixed guess and not
   from a link type. It grows under jitter and shrinks under stability, with bounds. This is the one place
   where latency materially changes behaviour and it must therefore be adaptive rather than configured.
4. **Discovery is a settings-page action, not a startup step, and it is understood to be local-only.** The
   operator taps "Find radios", the app acquires the multicast lock, broadcasts, collects replies for a bounded
   window (~2–3 s), releases the lock and presents a list. No background or periodic scanning — that would be a
   battery and privacy cost for a capability used once per radio.
5. **The multicast lock is scoped as tightly as possible**: acquired for the discovery window, released in a
   `finally`, never held while idle, because a held lock keeps the Wi-Fi radio awake.
6. **A discovered radio prefills the form; it does not auto-save.** The operator confirms and can rename the
   port before anything is persisted. Discovery is an input method, not a configuration authority.
7. **Manual entry is always available and is the only way to reach a radio that discovery cannot see** —
   across NAT, through a VPN, or on a network that filters broadcast. It is not a "WAN mode"; it is what you
   use when discovery has nothing to offer.
8. **Exposure is stated once, where the address is entered, and not branched on.** A localized note says that
   reaching a radio over the internet requires port forwarding or a VPN, that the protocol is unencrypted, and
   that exposing a radio to the internet is a decision the operator owns. The app does not attempt to detect
   whether an address is local: a subnet comparison is wrong under VPNs and behind NAT, and being wrong about
   topology is worse than not asking. The note is unconditional, which makes it accurate in every case.
9. **Reconnection is automatic with capped backoff and visible state**, identical for every topology. A dropped
   link recovers without operator action; a powered-off radio does not produce an infinite tight retry loop.
10. **No NAT traversal, no cloud relay, no automatic hole punching.** The operator uses port forwarding or a
    VPN. The app documents that and does not pretend to solve it.

## Alternatives considered

- **Treat WAN as a separate configuration** (an earlier draft of this ADR). Rejected: it duplicates settings
  that are already identical, and it forces the operator to classify their own network with vocabulary
  (LAN/WAN) that has no operational meaning in the app. The only real difference is latency, which the
  transport should absorb rather than be told about.
- **Offer a "high latency" toggle.** Tempting shortcut for the jitter buffer. Rejected: it is a setting whose
  correct value is knowable by the app (observed jitter) and guessable by the operator, which is exactly
  backwards. Adaptive sizing is both more correct and less UI.
- **Detect topology by subnet and adapt.** Rejected as unnecessary once behaviour is latency-adaptive, and
  actively harmful as a warning trigger — VPNs and NAT make the heuristic unreliable in both directions.
- **LAN only.** Rejected: remote operation is a main reason to integrate a radio at all, and it costs nothing
  extra once the transport is latency-tolerant.
- **Discovery only, no manual entry.** Rejected: it would make anything beyond the local subnet unreachable
  and a broadcast-filtering network unusable, with no workaround.
- **Background discovery with auto-reconnect to the last discovered address.** Rejected as a battery and
  privacy cost: the address is persisted once the port exists, so there is nothing to rediscover.
- **mDNS/DNS-SD instead of Icom's broadcast.** More standard, but the radio does not advertise via mDNS.
- **A cloud relay or rendezvous service to avoid port forwarding.** Would route every operator's audio through
  our infrastructure — a different product with a different trust model. Rejected decisively.
- **Hide the internet case behind a developer flag.** Would make the legitimate use case awkward while doing
  nothing about a user who ports-forwards anyway. Rejected in favour of an unconditional, accurate note.

## Consequences

- Positive: one code path, one set of settings, no topology question in the UI. Any address the phone can reach
  works, whether that is `192.168.1.50`, a VPN address or a dynamic DNS name.
- Positive: latency tolerance is a property the acceptance criteria can measure — the mock radio can inject
  delay and jitter, so "works at 300 ms" is a test, not a hope.
- Positive: remote operation needs no separate design, review or migration.
- Negative: making timeouts generous enough for 300 ms round trips means a dead LAN link takes longer to
  declare dead than it ideally would. Accepted: a slow failure is better than a false one, and the backoff
  makes the recovery invisible.
- Negative: latency-adaptive jitter buffering is harder to test than a fixed size, and a badly tuned adaptation
  is audible as dropouts. Mitigated by injecting delay/jitter profiles in the mock radio and asserting
  underruns and buffer depth against them.
- Negative: an unconditional exposure note will sometimes appear where there is no exposure (a VPN user).
  Chosen over a heuristic that is wrong in a way that matters.
- Neutral: no separate migration or persisted shape for the internet case, because there is no internet case.

## Revisit if

Icom adds encrypted transport on newer firmware or models, at which point the exposure note's text should
describe what is actually protected instead of what is not. Or if measurement shows that 300 ms round trips
genuinely cannot carry a seamless audio stream at 1200 baud, in which case the latency tolerance becomes a
stated operating limit with a measured number — not a new topology mode.
