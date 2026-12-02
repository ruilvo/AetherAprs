<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Phase 6 — M6: Icom control core and network transport

[Back to the roadmap](../ROADMAP.md)

**Goal.** An IC-705 (and, by descriptor, later Icom radios) as a first-class port: audio, PTT and CAT
from one session, over the radio's own network protocol, wherever the phone can reach it.

**Why sixth (and not earlier).** It depends on M2's per-port audio and mode profiles for its audio path,
and it is the largest and highest-risk milestone in the roadmap. Attempting it earlier would stall the
modes that are certain to work.

**Risk.** Very high. The protocol is reverse-engineered from community implementations, not a published
specification; firmware varies; audio format and framing details differ by model and by firmware
generation. The descriptor design (ADR-0021) exists to keep that variance out of the core, and the mock
radio exists so the core can be tested without the hardware in hand.

**What Phase 0 makes cheaper here.** `T-009` turned the port type into an enum with exhaustive
switches, so adding `Icom` is one enum member plus the compile errors the compiler points at — instead
of a `PortRecordMapper` default arm that would have silently persisted `record.Type = null`. `T-001`–
`T-004` gave the session lifecycle one owner, so the Icom session inherits one liveness registry instead
of two. `T-005`–`T-008` gave permissions one path, so the Icom network and USB permissions are members
of an existing set instead of new mechanisms.

---

#### T-062 — `Icom` as a port type

| | |
|---|---|
| Size | M |
| Depends on | T-009, T-034 |
| Closes | — |
| ADR | ADR-0020 |

**Files.** `AetherAprs/Configuration/PortType.cs`, new `AetherAprs/Configuration/IcomSettings.cs`,
`AetherAprs/Data/Mappers/PortRecordMapper.cs`, `AetherAprs/Configuration/PortTypeDisplayName.cs`,
`AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs`, `AetherAprs/Data/Entities/PortRecord.cs`

**Do exactly this.**

1. Add `Icom = 4` to `PortType`. **Number 4 is permanent** — this is why `T-002`'s mapping test matters.
2. `IcomSettings : IPortTypeSettings` with `Type => PortType.Icom`, a `ModemProfile` selection, and an
   `IcomLinkSettings` (T-063). It mirrors `KissSettings`' shape: a port type with a polymorphic link.
3. Follow the compiler. Every exhaustive switch that `PortType` feeds — the mapper, the display name,
   the name template, the editor's section projections from `T-011` — now fails to compile until it
   handles `Icom`. That is the design working; do not add a `default` arm anywhere.
4. `PortRecordMapper` gains the `"icom"` storage string, one row branch, and a `ReportUnusable` path for
   missing rows. The string literal exists only in that file (`A020`).

**Write these tests first.** Append to `PortTypeMappingTests`

- `EveryPortType_RoundTripsThroughItsRecord` already iterates the enum — it will now cover `Icom` with no
  edit. Confirm it does, and confirm it would have caught a missing mapper branch.
- `Icom_HasADisplayNameAndANameTemplate` — the T-009 test covers it; if it fails, the name template has
  a `default` arm that should not exist.

**Do not.** Do not add a `default:` arm to make the build green. The build is telling you a consumer
exists that you have not handled.

**Done when.** Every `PortType` switch is exhaustive, the round-trip test covers four types, and the
editor shows an empty Icom section (T-064 fills it).

---

#### T-063 — The link settings hierarchy

| | |
|---|---|
| Size | M |
| Depends on | T-062 |
| Closes | — |
| ADR | ADR-0020, ADR-0023 |

**Files.** new `AetherAprs/Configuration/IcomLinkSettings.cs`,
new `AetherAprs/Configuration/IcomNetworkLinkSettings.cs`,
`AetherAprs/Data/Mappers/PortRecordMapper.cs`, `AetherAprs/Data/Entities/PortRecord.cs`

**Do exactly this.**

1. `IcomLinkSettings` is the hierarchy root, mirroring `IKissTransportSettings` exactly — same shape,
   same persistence pattern, same defensive read. A second hierarchy with a different shape for the same
   concept is the duplication this roadmap exists to remove.
2. `IcomNetworkLinkSettings` — host, port, and nothing else. Credentials are **not** here (T-071).
3. Persist it as a separate owned row on `PortRecord`, as KISS transport settings already are.

**Write these tests first.** `AetherAprs.Tests/Configuration/IcomLinkSettingsTests.cs`

- `ANetworkLink_RoundTripsThroughItsRecord`.
- `AMissingLinkRow_IsReportedUnusableButThePortStaysIcom` — the operator edits an Icom port, not an
  untyped one. This is the existing KISS behaviour and must not diverge.

**Done when.** Both tests pass.

---

#### T-064 — The model descriptor and catalog

| | |
|---|---|
| Size | M |
| Depends on | T-063 |
| Closes | — |
| ADR | ADR-0021 |

**Files.** new `AetherAprs/Modems/Icom/IcomModelDescriptor.cs`, new `AetherAprs/Modems/Icom/IcomModelCatalog.cs`

**Do exactly this.**

1. `IcomModelDescriptor` — `sealed record` with: model id, display name, the CI-V address, the
   frequency range, the supported modes, the audio format (sample rate, channels, sample width), and the
   protocol generation. **Every firmware-dependent fact is a field here**, not an `if` in the core.
2. `IcomModelCatalog` — the descriptor table, `IC-705` first. `TryFind(string modelId, out descriptor)`.
3. No `switch` on model id anywhere in the core. The core asks the descriptor.

**Write these tests first.** `AetherAprs.Tests/Modems/Icom/ModelCatalogTests.cs`

- `TheIc705_IsPresentAndComplete` — every field non-default.
- `AnUnknownModel_FailsToResolveRatherThanGuessing` — the descriptor is how variance is contained; a
  guess puts it back in the core.

**Done when.** Both tests pass.

---

#### T-065 — The CI-V codec

| | |
|---|---|
| Size | M |
| Depends on | T-064 |
| Closes | — |
| ADR | ADR-0021, ADR-0027 |

**Files.** new `AetherAprs/Modems/Icom/IcomCivCodec.cs`

**Do exactly this.**

1. Build and parse CI-V frames: preamble, address pair, command, sub-command, BCD-encoded data, end of
   message. `Encode(...)` and `TryDecode(ReadOnlySpan<byte>, out IcomCivFrame)`.
2. One codec, shared by the network link (T-069) and later the USB link (T-080). That sharing is the
   whole reason the USB milestone is small.
3. Frame **types** and **lengths** may be logged. Contents may not — the frequency an operator is tuned
   to is a location fact (roadmap §7.4).

**Write these tests first.** `AetherAprs.Tests/Modems/Icom/CivCodecTests.cs`

- `AKnownFrequencyRequest_ProducesTheDocumentedBytes` — a committed golden vector.
- `AKnownFrequencyResponse_IsParsedExactly` — BCD round trip at the boundaries (e.g. 144.000 MHz).
- `ATruncatedFrame_IsRejectedNotGuessed`.
- `TheSameCodec_EncodesForTwoDifferentAddresses` — proves it is address-parameterised, not hardcoded.

**Done when.** Four tests pass.

---

#### T-066 — Token authentication

| | |
|---|---|
| Size | L |
| Depends on | T-065 |
| Closes | — |
| ADR | ADR-0022 |

**Files.** new `AetherAprs/Modems/Icom/IcomTokenHandshake.cs`

**Do exactly this.**

1. Token handshake as the primary path: request, challenge, response, session establishment. Legacy `0x80`
   login is **not** implemented in this task (ADR-0022 defers it).
2. Every handshake failure is a closed set of outcomes — `WrongCredentials`, `TokenExpired`,
   `ProtocolMismatch`, `Unreachable` — with explicit values, not exception types.
3. Log success or failure only. Never the token, never the password, never the challenge bytes.

**Write these tests first.** `AetherAprs.Tests/Modems/Icom/TokenHandshakeTests.cs`

- `AValidHandshake_EstablishesASession` against the mock radio (T-075).
- `AWrongPassword_ReturnsWrongCredentials_NotAnException` — the outcome is a value the UI can render.
- `ATokenExpiry_MidSession_IsReportedAsExpiredNotAsUnreachable`.
- `TheHandshake_LogsNoSecret` — a `RecordingLogger` assertion that no line contains the credential. This
  is the privacy rule as a test.

**Done when.** Four tests pass.

---

#### T-067 — The session state machine

| | |
|---|---|
| Size | L |
| Depends on | T-066, T-001, T-002 |
| Closes | — |
| ADR | ADR-0021, ADR-0025 |

**Files.** new `AetherAprs/Modems/Icom/IcomSession.cs`, `AetherAprs/Modems/IAprsModem.cs`

**Do exactly this.**

1. `IcomSession : IAprsModem` with an explicit state machine: `Disconnected`, `Handshaking`, `Connected`,
   `Reconnecting`, `Stopping`. Every member has an explicit numeric value (it is telemetered).
2. Transitions are guarded by a transition table, the way `PortSession` already is. A transition that is
   not in the table returns a refusal, it does not throw.
3. Keepalive: a periodic request with a timeout, and a missed-count threshold that triggers
   `Reconnecting`. The threshold is a descriptor field, not a constant.
4. `Capabilities` reports the descriptor's supported modes and that it can key a transmitter (CAT).

**Write these tests first.** `AetherAprs.Tests/Modems/Icom/IcomSessionTests.cs`

- `EveryTransition_IsAllowedOrRefusedByTheTable` — a `[Theory]` over the state × trigger matrix.
- `AMissedKeepalive_EntersReconnectingBeforeReportingThePortDown` — the port does not flap on one
  missed packet.
- `ACancelledHandshake_LeavesTheSessionDisconnected`.
- `EveryState_HasAnExplicitNumericValue`.

**Do not.** Do not give the Icom session its own liveness flag. It reports through `IAprsModem`, and the
port's liveness is the port manager's fact (T-001–T-004).

**Done when.** Four tests pass.

---

#### T-068 — The audio jitter buffer

| | |
|---|---|
| Size | M |
| Depends on | T-067 |
| Closes | — |
| ADR | ADR-0025 |

**Files.** new `AetherAprs/Modems/Icom/IcomAudioJitterBuffer.cs`

**Do exactly this.**

1. A bounded buffer between the network receive loop and the audio read: it absorbs network jitter and
   **drops the oldest block** when the consumer falls behind, counted in
   `ModemStatistics.DroppedSampleBlocks`. It is `Channel.CreateBounded` owned by this type (`A007`).
2. Its depth adapts within a floor and a ceiling derived from measured jitter — a fixed depth is a guess
   that fails on the first slow network.
3. Underrun produces silence, never a repeat of the previous block. Repeating samples corrupts the
   decoder in a way that looks like noise.

**Write these tests first.** `AetherAprs.Tests/Modems/Icom/JitterBufferTests.cs`

- `AVaryingArrivalRate_ProducesContinuousOutput` — inject jitter, assert no gap.
- `AConsumerThatStops_UnderrunsAsSilence_NotAsRepeatedSamples`.
- `Overflow_DropsTheOldestAndCounts`.
- `TheDepthAdaptsWithinItsFloorAndCeiling`.

**Done when.** Four tests pass.

---

#### T-069 — The network transport

| | |
|---|---|
| Size | L |
| Depends on | T-067 |
| Closes | — |
| ADR | ADR-0023 |

**Files.** new `AetherAprs/Modems/Icom/IIcomTransport.cs`,
new `AetherAprs/Modems/Icom/IcomNetworkTransport.cs`

**Do exactly this.**

1. One latency-tolerant UDP transport for any reachable address. **No separate LAN and WAN topology mode** —
   ADR-0023 rejects that split, and the roadmap inherits the decision.
2. Control frames and audio go over the same socket with the documented framing; one sequence counter,
   one receive loop, one socket lifetime.
3. `IIcomTransport` exists because T-080 adds a second implementation (USB). It is the one interface in
   this phase that earns its existence through two real implementations.

**Write these tests first.** Append to `IcomSessionTests` and new
`AetherAprs.Tests/Modems/Icom/NetworkTransportTests.cs`

- `AConnectionSurvivesAPacketLossBurst`.
- `KillingThePeer_MidSession_IsReportedAsUnreachableAndDoesNotSpin` — the acceptance criterion; include a
  socket-count assertion so a leak fails.
- `Reconnecting_ReusesNothingFromThePreviousSocket` — the sequence counter resets.

**Done when.** Three tests pass, and the socket-count assertion is not written as "looks about right".

---

#### T-070 — Discovery

| | |
|---|---|
| Size | M |
| Depends on | T-069 |
| Closes | — |
| ADR | ADR-0023 |

**Files.** new `AetherAprs/Modems/Icom/IcomDiscoveryService.cs`,
`AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs`

**Do exactly this.**

1. Broadcast discovery as a **local-only convenience**, plus manual `host:port` entry that works for any
   reachable address including over the internet.
2. Discovery failure is not an error: the manual field is the primary path and discovery is an assist.
   Nothing in the UI blocks on discovery.
3. Keepalive reason: a discovered-but-not-connected radio holds **no** keep-alive. Only a connected
   session does (T-073).

**Write these tests first.** `AetherAprs.Tests/Modems/Icom/DiscoveryTests.cs`

- `AManualAddress_IsAcceptedWithoutDiscovery`.
- `DiscoveryFindingNothing_LeavesTheFormUsable` — the failure case an operator actually hits.
- `ARepeatedReply_DoesNotListTheSameRadioTwice`.

**Done when.** Three tests pass.

---

#### T-071 — Credentials through the secret protector

| | |
|---|---|
| Size | M |
| Depends on | T-062 |
| Closes | — |
| ADR | ADR-0024 |

**Files.** `AetherAprs/Configuration/IcomSettings.cs`, `AetherAprs/Data/Mappers/PortRecordMapper.cs`,
`AetherAprs/Services/Security/` (reuse the existing protector path)

**Do exactly this.**

1. Credentials go through `ISecretProtector` — Keystore on Android — reusing the exact path `PortRegistry`
   already implements for APRS-IS. This is a reuse task, not a new mechanism.
2. A lost key produces `CredentialsUnavailable` on that port and **leaves every other port working**. The
   port list must not fail to load because one secret cannot be decrypted.
3. Never log a credential, at any level, including in an exception message.

**Write these tests first.** `AetherAprs.Tests/Data/Mappers/IcomCredentialTests.cs`

- `ACredential_RoundTripsThroughTheProtector`.
- `AProtectorThatLosesItsKey_MarksOnlyThatPortUnavailable`.
- `NoLogLine_ContainsTheCredential` — a `RecordingLogger` sweep over a full connect attempt.

**Done when.** Three tests pass.

---

#### T-072 — Network audio as an audio backend

| | |
|---|---|
| Size | L |
| Depends on | T-029, T-068 |
| Closes | — |
| ADR | ADR-0020, ADR-0026 |

**Do exactly this.**

1. The Icom session's audio presents the **same** `IAudioCaptureSession` / `IAudioPlaybackSession` contract
   a soundcard does, fed from the jitter buffer. `AfskModem` and the mode profiles are unchanged — that is
   the acceptance criterion of the design, not a nicety.
2. No Icom-specific modem, no Icom-specific demodulator, no parallel audio path.
3. `SampleRate` reports the descriptor's audio rate, so the sample-rate gate (T-057) applies to a network
   port exactly as it applies to a soundcard.

**Write these tests first.** `AetherAprs.Tests/Seams/IcomAudioSeamTests.cs`

- `TheIcomSession_SatisfiesTheSameContractAsASoundcard` — an agreement test between two real
  implementations of one interface.
- `AnAfskFrame_SurvivesTheNetworkAudioPathInLoopback` — the mock radio's loopback, decoded by the shared
  modem. If this fails, the audio contract is not actually shared.

**Done when.** Both pass against the mock radio.

---

#### T-073 — The keep-alive reason

| | |
|---|---|
| Size | S |
| Depends on | T-067, T-072 |
| Closes | C2-015 (partial) |
| ADR | ADR-0025 |

**Files.** `AetherAprs/Services/Platform/KeepAliveReason.cs` (add a member),
`AetherAprs/Services/Platform/KeepAliveService.cs`, `AetherAprs/Android/AndroidManifest.xml` (only if a
new service type is needed)

**Do exactly this.**

1. Add `NetworkAudio = <next explicit value>` to `KeepAliveReason`. Explicit numeric values: the enum is
   telemetered and persisted in the service state.
2. The session acquires the reason on connect and releases it on every exit path, including cancellation
   and fault. One acquire, one release — the existing `KeepAliveService` counts reasons, so the count is
   the proof.
3. Feature code never names `IForegroundService` (`A008`).

**Write these tests first.** Append to `KeepAliveSeamTests` (created in Phase 8) or write
`AetherAprs.Tests/Seams/KeepAliveSeamTests.cs` now

- `EveryExitPath_ReleasesTheReasonExactlyOnce` — a `[Theory]` over connect failure, cancellation, fault,
  operator stop. The count returns to zero every time.
- `EveryKeepAliveReason_HasAnExplicitNumericValue`.

**Done when.** Both pass and a leaked reason fails the first one.

---

#### T-074 — The EF migration for the Icom port type

| | |
|---|---|
| Size | M |
| Depends on | T-062, T-063, T-071 |
| Closes | — |
| ADR | ADR-0020 |

**Do exactly this.**

1. `dotnet tool restore`, generate the migration with the pinned `dotnet-ef`.
2. New owned rows: Icom settings, Icom network link settings, protected credentials. New columns on
   `PortRecord` for the `"icom"` discriminator (the `Type` column already exists and is a string).
3. **Review the generated migration before applying it.** Confirm no drop, no rename, no type change on
   an existing column. If it proposes any, stop and report.
4. Write the upgrade test: a database created at the previous migration must open, list every existing
   port unchanged, and save a new Icom port.

**Done when.** The migration is reviewed, the upgrade test passes, and the port list loads with a mixed
set of all four port types.

---

#### T-075 — The mock radio

| | |
|---|---|
| Size | L |
| Depends on | T-069 |
| Closes | — |
| ADR | ADR-0021, ADR-0029 |

**Files.** new `AetherAprs.Tests/Modems/Icom/MockIcomRadio.cs`

**Do exactly this.**

1. A test double speaking the token handshake, CI-V echo and audio loopback over loopback UDP, built from
   the descriptor table so it can simulate more than one model.
2. It can be told to: drop a keepalive, return a wrong password, close mid-session, reply slowly, and
   reply with a different sample rate. Every acceptance criterion below needs one of those.
3. It is deterministic and needs no hardware, so it runs in CI.

**Done when.** The mock is used by every test in T-066, T-067, T-069 and T-072 — no test reaches for a
real socket or a real radio.

---

#### T-076 — Protocol acceptance

| | |
|---|---|
| Size | M |
| Depends on | T-075 |
| Closes | — |
| ADR | ADR-0021, ADR-0026 |

**Files.** `AetherAprs.Tests/Modems/Icom/IcomAcceptanceTests.cs`

**Do exactly this.** The acceptance criteria as tests:

1. `ConnectKeySendAndReceiveOverLoopbackUdp` — PTT, an APRS frame out and back, frequency and mode in the
   statistics.
2. `KillingTheMockMidSession_ReportsASpecificReasonAndRetriesWithBackoff` — plus: no spin, no socket leak
   (connection-count assertion).
3. `AWrongPassword_ProducesOneLocalizedErrorAndOneLogEvent` — exactly one, asserted.
4. `The9600LoopbackResult_IsRecorded` — measure it through network audio per ADR-0026 and record whatever
   it is. Do not skip because the answer might be disappointing.

**Done when.** All four pass or are recorded as measured failures with the ADR updated.

---

#### T-077 — Close M6

| | |
|---|---|
| Size | S |
| Depends on | T-062 … T-076 |

1. `README.md`: the feature list and ports table gain the Icom row; the requirements section notes the
   radio's network setup, that reaching it over the internet needs port forwarding or a VPN, and that the
   protocol is unencrypted.
2. Update ADR-0021's Consequences with the measured protocol facts and ADR-0026's with the audio result.
3. Record the falsification outcome: if token auth could not be completed, say so and cite the decision.

---

#### T-078 — The deferred Icom items, recorded

| | |
|---|---|
| Size | S |
| Depends on | T-077 |
| Closes | — |
| ADR | ADR-0022 |

Write the deferred items into the ADR corpus rather than into a comment:

1. Legacy `0x80` login — deferred, with the trigger that promotes it (token auth cannot be completed on
   the radio in hand).
2. Icom Bluetooth remote control — not planned.
3. Icom scope stream — out of scope until a spectrum view exists.

Each is a "Revisit if" line, which is exactly what that MADR section is for.
