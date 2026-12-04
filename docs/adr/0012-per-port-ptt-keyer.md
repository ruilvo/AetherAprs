<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0012: Per-port PTT keyer replaces the global PTT service

## Status

Accepted — 2026-11-29

## Context

`IPttService` is a process singleton with four members: `SupportsPhysicalPtt`, `Engage()`, `Release()`,
`TryEngage()` returning `AudioTransmitBlockReason`. Android's implementation,
`PttService(AudioRoutePlatformSource audioRoute, AudioTransmitGate routeGate, ILogger<PttService>?)`,
keys the transmitter by setting `AudioManager.Mode = Mode.InCommunication` and
`SpeakerphoneOn = true` under a `#pragma warning disable CA1422` (deprecated on API 31+ with no direct
replacement), and refuses to key when the audio route gate reports a block reason
(`FocusLost`, and the other `AudioTransmitBlockReason` values).

That is a *speaker-mic* keying mechanism: it holds the phone next to the radio's microphone input and
lets VOX or the handset's own keying do the rest. It says so itself — `AfskSettings.PttMode` is
`enum PttMode { Vox = 0, SpeakerMic = 1 }`, and `AfskModem.SendAsync` reads
`bool pttKeyed = _settings.PttMode != PttMode.Vox` before calling `TryEngage()`.

It is not a keyer for a radio. It cannot:
- key a radio over CAT, CI-V or a network session (ADR-0020, ADR-0027);
- key an interface over a serial RTS/DTR line;
- coexist with per-port devices, since the route gate is global;
- express what it can do per port, only a single `SupportsPhysicalPtt` for the whole app.

Every planned feature needs keying that differs per port: the IC-705 keys over its own control channel,
a future serial interface keys over a control line, and a phone-only setup keys by speaker-mic routing or
not at all.

## Decision

Replace `IPttService` with a **per-port keyer** created by a factory, with declared capabilities.

```csharp
public interface IPttKeyer : IAsyncDisposable
{
    PttCapabilities Capabilities { get; }
    ValueTask<PttResult> KeyAsync(CancellationToken cancellationToken);
    ValueTask ReleaseAsync(CancellationToken cancellationToken);
}

public sealed record PttCapabilities(
    bool CanKey,
    bool RequiresAudioFocus,
    PttTimingHint TimingHint);   // e.g. MinimumTxDelayMs, ReleaseSettleMs
```

Design rules:

1. **A keyer is created per port by `IPttKeyerFactory`, from the port's settings and device selection.**
   `ModemFactory` passes it to the modem; the modem no longer knows how keying works. There is no global
   keyer.
2. **`PttMode` becomes a discrimination of keyer kind, not a boolean.** The existing
   `enum PttMode { Vox, SpeakerMic }` is retained for the soundcard port (it is persisted, and it
   genuinely describes what the operator chose), and the factory maps it: `Vox` → a no-op keyer whose
   `CanKey` is false; `SpeakerMic` → the Android route keyer wrapping the existing
   `AudioRoutePlatformSource`/`AudioTransmitGate` logic, unchanged in behaviour.
3. **The route gate stays, but becomes per-keyer.** `AudioTransmitGate` is currently a singleton guarding
   "is it safe to key". With one keyer per port, each speaker-mic keyer holds its own gate; the underlying
   `AudioRoutePlatformSource` remains a singleton because it observes a genuinely global fact (the
   device's audio route). The distinction: *observation* is global, *permission to key* is per port.
4. **`TryEngage` becomes async.** Keying an Icom radio is a network round trip with a timeout; a
   synchronous `bool` cannot express it. `SendAsync` already awaits, so this is not a burden, and it means
   every keyer's failure is a typed result rather than a thrown exception plus a separate reason value.
5. **The modem keeps its timing contract.** `SendAsync` still awaits `TxDelayMs` after keying and
   `TxTailMs` before release. `PttTimingHint` lets a keyer raise the *minimum* delay (an Icom radio may
   need longer than the default 300 ms for its relay), and the modem takes the maximum of the setting and
   the hint. The operator's setting is never silently violated downward.
6. **Release is guaranteed.** Today the modem releases in a `finally`. That contract is preserved and
   strengthened: `IPttKeyer` is `IAsyncDisposable`, and disposal releases if still keyed, so a
   crashed or cancelled send cannot leave a transmitter on. This is the safety-critical property of the
   whole design — an un-released PTT is a jammed channel.
7. **Animation and audio-focus handling stay in `Services/UI/` or the platform layer.** `A002` still
   holds: feature code never touches `Dispatcher.UIThread`.
8. **`PttMode.SpeakerMic` on a platform with no physical keying remains honest.** `CanKey` false ⇒ the
   settings page offers only VOX, exactly as `SupportsPhysicalPtt` did, but now per port.

## Alternatives considered

- **Extend `IPttService` with an `IPttKeyer TryKey(portId)` and keep the singleton registry.** Halfway
  house: less churn, but it keeps a global object whose only content is a dictionary of per-port things,
  and the architecture tests would have to be relaxed to allow modems to reach it. Rejected: the factory
  already exists in the right place (`ModemFactory`) and can own this.
- **Keep keying inside the modem, with an `IPtt` strategy chosen by port type.** Tempting, but then the
  modem owns Android routing concerns and the IC-705 keying protocol. Rejected: ADR-0008's principle is
  that transports and devices vary while the DSP does not.
- **Keep `TryEngage()` synchronous and make the Icom keyer block.** A network round trip blocking a
  `Task`-based send path invites deadlocks and hides timeouts. Rejected.
- **Model keying as part of the audio session** (a "duplex session" that keys). Superficially tidy, but
  keying is not audio — a port can have audio without keying (receive-only) and could key without audio
  (a control-only port). Rejected.
- **A single global lock so only one port can transmit at a time.** Genuinely needed for a shared
  transmitter, but it belongs to the *transmit policy* (`IPortTransmitPolicy`, which already exists), not
  to the keyer. Rejected here, noted there: the Icom port's own session can refuse a second key, and
  `PortTransmitPolicy` already serialises outbound traffic per port.

## Consequences

- Positive: the IC-705 can be keyed over its own protocol without the modem knowing what CI-V is.
- Positive: the safety property (no stuck transmitter) becomes structural — disposal releases — rather
  than a `finally` someone might remove.
- Positive: `PttCapabilities` gives the UI a per-port fact, which is what ADR-0005's capability record
  expects.
- Negative: `AfskModem`'s constructor changes again (it takes `IPttKeyer` instead of `IPttService`), and
  every test that substitutes `IPttService` must be rewritten. Combined with ADR-0008, M2 rewrites most
  of `AfskModemTests`; that is the cost of doing this properly and it is front-loaded deliberately.
- Negative: `AudioTransmitGate`'s lifetime changes from singleton to per-keyer, which subtly changes when
  `CheckBeforeTransmit` runs. Requires care and a test: two ports, one keyed, the other blocked on a route
  change, must not interfere.
- Neutral: `AudioTransmitBlockReason` and `AudioRouteBlockedException` survive unchanged; they are still
  the vocabulary of "why keying was refused".

Implementation note (T-037, 2026-12-04): `IPttKeyerFactory`/`IPttKeyer` replace `IPttService`.
`NoOpPttKeyer` is the `Vox` keyer (`CanKey` false), `AndroidPttKeyer` wraps the speaker-routing and
audio-focus logic and holds its own keyed/focus state and route gate, and `AfskModem` keeps the
`TxDelayMs`/`TxTailMs` contract and unkeys in a `finally`. Disposal unkeys a still-keyed transmitter,
and `PttCapabilities` is what the modem reports as `CanKeyTransmitter`. `PttMethod` and
`AudioDeviceDirection` carry explicit numeric values.

## Revisit if

A future head (desktop, or a second Android head) needs keying mechanisms this shape cannot express —
for example a GPIO or a USB HID PTT. That would be a new `IPttKeyer` implementation and a new enum value,
which is precisely the extension point this design provides; only a failure to express *timing* would
require revisiting the interface.
