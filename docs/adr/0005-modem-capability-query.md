<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0005: Capability query on `IAprsModem`

## Status

Accepted — 2026-11-29

## Context

`IAprsModem` exposes exactly: `PacketReceived`, `ReceiveError`, `Start()`, `StopAsync()`,
`SendAsync(AprsPacket, CancellationToken)`. Nothing lets a caller ask what the modem can do.

The port settings UI therefore cannot distinguish ports. Once `SoundcardSettings` carries a mode
(ADR-0007), the settings page needs to know:

- Which modes this port can offer (a device reporting 22050 Hz cannot do 9600; ADR-0017).
- Whether the port can transmit at all (receive-only ports exist as flags on `PortConfig`).
- Whether the port can key a transmitter physically, or only via VOX — a fact currently exposed as
  `IPttService.SupportsPhysicalPtt`, a *global* fact that becomes per-port in M2 (ADR-0012).
- Whether it has an audio device at all, which for a network port may depend on connection state.

Without this, the UI's only options are to hardcode what each port type supports (which is what it
does today, implicitly, and which breaks the moment a device-dependent mode exists) or to let the
operator select impossible combinations and fail at start time.

There is a second, quieter need: tests. A capability value is a fact a test can assert. "The 9600 mode
is not offered on this device" is testable; "the UI does not show it" is only testable through the view
model, which adds UI coupling to a DSP concern.

Edit made while implementing this decision (T-020). Three details changed as the code was written,
and the record follows the code:

- `MinimumSampleRate` is a `SampleRate?`, not an `int`. A rate that can only be positive is a value
  object (ADR-0034), and `null` is how a modem that decodes no samples at all states that — `SampleRate`
  cannot hold the `0` this ADR's rule 5 proposed.
- `ModemCapabilities` lives in `Modems/`, beside `ModemProfile` and `ModemMode`, rather than in
  `Modems/Aprs/`. It is a fact about a modem, and `IAprsModem` is its reader; both folders satisfy
  `DependencyDirectionTests`.
- `RequiresNetworkConnection` is kept although the roadmap's task summary lists four fields. This ADR
  requires it and the APRS-IS modem needs it to answer honestly.

## Decision

Add a capability query to `IAprsModem`, as a synchronous property returning an immutable record:

```csharp
public interface IAprsModem
{
    ModemCapabilities Capabilities { get; }
    // ... existing members unchanged
}

public sealed record ModemCapabilities(
    IReadOnlyList<ModemMode> SupportedModes,
    int MinimumSampleRate,
    bool CanTransmit,
    bool CanKeyTransmitter,
    bool RequiresNetworkConnection);
```

Design rules, each of which is a decision:

1. **It is a property, not a method.** Capabilities are known at construction from the device
   selection and profile, never by probing. A method invites a caller to think it might do I/O.
2. **It is immutable and value-equal.** Records make it usable in tests and in a Settings-equality
   check without ceremony.
3. **It is available before `Start()`.** The settings UI asks a modem that is not running, so the
   implementation must derive it from configuration and device descriptors, never from live state.
   The exception is `RequiresNetworkConnection`, which describes a property, not a current condition;
   live connection state belongs in `ModemStatistics`/telemetry, not here.
4. **`SupportedModes` is ordered by preference**, so a UI can default to the first.
5. **Absence is explicit.** A port with no audio device reports `SupportedModes` empty and
   `MinimumSampleRate` 0 — a state the UI renders as "no audio device selected", not as an error.
6. **The record lives in `Modems/Aprs/`**, contains no UI types, and therefore satisfies
   `DependencyDirectionTests`.

Composition: `ModemFactory` builds the modem, so it is the factory's job to combine the port
configuration with device facts. The factory must not answer capability questions on the modem's
behalf — the modem owns the answer, and the factory passes it the device descriptor it needs to
compute one.

Non-audio modems implement it trivially: `AprsIsModem` returns no modes, `CanTransmit` true,
`CanKeyTransmitter` false, `RequiresNetworkConnection` true; `AprsRfModem` (KISS) returns an empty mode
list (it does not decode — the TNC does) and `CanKeyTransmitter` false.

## Alternatives considered

- **`bool Supports(ModemMode mode)`.** Simpler call site, but it invites per-mode probing and cannot
  express "no audio device", which is the state that matters most for a UI. Rejected.
- **An async `GetCapabilitiesAsync()`, since the Icom session may need to ask the radio.** Tempting for
  the network case, but it makes the settings page async to render a dropdown, and the *capability* of
  an Icom port is a property of the model descriptor (ADR-0021), not of the live connection. Live facts
  go in telemetry. Rejected.
- **Keep capabilities in the port config and let the UI read that.** Puts the answer in two places and
  makes it stale as soon as a device is unplugged. Rejected.
- **An `IPortCapabilityProvider` service keyed by port id.** Extra indirection with no benefit, and it
  would need a lifetime and a cache. Rejected.
- **Nothing: hardcode per port type in the view model.** The status quo. Rejected because
  device-dependent modes make it wrong, and because the view model then owns a fact the DSP layer
  should own.

## Consequences

- Positive: the settings UI renders facts instead of guessing, and impossible combinations become
  unselectable rather than failures at start.
- Positive: device-dependent capability (sample-rate floor, ADR-0017) has exactly one home.
- Positive: capability becomes a unit-testable value, so "9600 is refused at 22050 Hz" is a test in the
  modem layer with no UI involved.
- Negative: every `IAprsModem` implementation must now supply it, including test doubles. That is a
  mechanical change, but it touches every existing fake — a real cost in a suite this size.
- Negative: `ModemCapabilities` must stay dependency-free to satisfy the architecture tests, which
  forbids representing a device with an Android type. `MinimumSampleRate` as a `SampleRate?` is the
  consequence: it expresses the device requirement without naming the device, and `null` means the
  modem makes no audio demand at all.
- Implemented at M1 close (T-027): the three catalogued modes answer with floors of 8000 Hz
  (Bell 202), 8000 Hz (HF 300) and 44100 Hz (G3RUH); the AFSK modem reports the profile's own mode, the
  KISS and APRS-IS modems answer `NoLocalDecoder`/`NetworkLink` because they decode no audio, and
  `CanKeyTransmitter` follows the port's PTT mode (`Vox` never keys, `SpeakerMic` follows the platform).
  No UI reads the answer yet: the save-time and start-time gates are M2 work (ADR-0017), so the
  capability query is a fact with no consumer until then.

## Revisit if

Capabilities need to be *dynamic* — if the Icom port's supported modes genuinely depend on what the
radio reports after connecting, and no descriptor can predict it. At that point a separate
`IModemCapabilitySource` with a change notification is the answer, and this ADR is superseded rather
than quietly relaxed.
