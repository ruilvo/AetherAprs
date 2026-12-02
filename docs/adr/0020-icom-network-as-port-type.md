<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0020: Icom network link as its own port type reusing the modem

## Status

Accepted — 2026-11-29

## Context

An IC-705 over its network connection provides three things at once that a soundcard port gets from two
unrelated places:

- **Audio**, in both directions, over the radio's own network audio stream.
- **PTT**, as a control message on the same session, not by routing the phone's speaker to a microphone.
- **CAT**, as CI-V over the same control channel (and over USB, ADR-0027), which a soundcard port has no
  concept of at all.

The existing port model is `IPortTypeSettings` with three derivations — `AprsIsSettings`, `KissSettings`,
`AfskSettings` — persisted flattened by `PortRecordMapper`, each mapping to one modem in `ModemFactory`.
It is worth quoting the existing KISS design because it is the precedent:

```csharp
public interface IKissTransportSettings { IKissTransportSettings Clone(); }
```

> Note (2026-12-02): ADR-0033 removed the `[JsonPolymorphic]`/`[JsonDerivedType]` attributes this ADR
> originally showed. Port configuration is stored in SQLite, not the settings JSON, and
> `PortRecordMapper` is the only place that translates a port or transport to its stored discriminator.
> Read the shapes below as settings types, not as JSON metadata; the mapper gains the `IcomSettings` arm
> when M6 adds `PortType.Icom`.

A port type (`KissSettings`) with a polymorphic *transport* beneath it. The same shape fits Icom exactly:
one port type, with a polymorphic link (network now, USB in M7).

Three placements were considered for the radio:

1. A device kind on the soundcard port (a dropdown entry "Icom radio").
2. A shared radio session that soundcard ports reference.
3. Its own port type.

The decisive consideration is where the *session lifecycle* lives. An Icom session has connection state,
credentials, reconnection, keepalive, and a foreground service. A soundcard port's lifecycle is
"open a device, start capturing". Putting a network session inside `SoundcardSettings` means the
soundcard port type owns reconnect logic, which no other part of it does; and it means a soundcard port
can fail to start for reasons (network) that the port type's own validation knows nothing about.

## Decision

**`IcomSettings : IPortTypeSettings` is its own port type, and its audio path is a backend for the shared
modem rather than a second modem.**

Shape:

```csharp
public sealed class IcomSettings : IPortTypeSettings
{
    public PortType Type => PortType.Icom;            // member added with M6/T-070
    public ModemMode Mode { get; set; } = ModemMode.Bell202_1200;
    public int TuneOffsetHz { get; set; }
    public PttMode PttMode { get; set; }              // reused vocabulary
    public int TxDelayMs { get; set; } = 300;
    public int TxTailMs { get; set; } = 50;
    public int SlotTimeMs { get; set; } = 100;
    public byte Persist { get; set; } = 63;
    public IIcomLinkSettings? Link { get; set; }      // "net" now, "usb" in M7
    public string? RadioAddress { get; set; }         // CI-V address override, optional
    public string? UserName { get; set; }
    public string? ProtectedPassword { get; set; }    // via ISecretProtector (ADR-0024)
    public IPortTypeSettings Clone() => ...;
}

public interface IIcomLinkSettings { IIcomLinkSettings Clone(); }
```

Rules:

1. **One port, one radio.** The Icom port binds a radio: its audio, its keying and its CAT come from the
   same session. A second port means a second radio (or a second link to the same radio, which the session
   will refuse).
2. **The modem is unchanged.** `ModemFactory` builds a `SoundcardModem`-equivalent with the *same* modulator,
   demodulator, DSP worker, FX.25 and profile machinery; the only difference is that its
   `IAudioCaptureSession`, `IAudioPlaybackSession` and `IPttKeyer` are backed by the Icom session instead of
   a device (ADR-0008, ADR-0012). The design stance — one DSP stack, many backends — is what makes this
   possible, and this ADR is where it pays.
3. **Mode profiles are shared.** `IcomSettings.Mode` is the same `ModemMode` enum. A 705 port can run
   `Bell202_1200`, `Hf300` or `G3Ruh_9600` exactly like a soundcard port, subject to the same sample-rate
   floor (ADR-0017) and the same declare-don't-probe rule (ADR-0019) — with network audio's capability unknown
   until measured (ADR-0026).
4. **The session is owned by the port, constructed by the factory.** `A004`/`A005` still hold: `ModemFactory`
   constructs it, `PortSessionManager` holds it, nothing else touches it.
5. **The port type owns link settings, not protocol behaviour.** `IIcomLinkSettings` describes *how to
   reach* the radio (address, ports, credentials reference). Model capability, CI-V address defaults and
   quirks live in a descriptor (ADR-0021), not in settings.
6. **Duplicate TX timing fields are deliberate.** The Icom port repeats `TxDelayMs`/`TxTailMs`/`SlotTimeMs`/
   `Persist` rather than sharing them with `SoundcardSettings`. They are per-radio values (a 705's relay and
   the IC-9700's differ), and a shared holder would force coupling between two port types through a
   composition that has no natural owner.
7. **The transport name is user-visible and distinct.** `OwnedPortModem(modem, ...)` reports `"IC-705"` or
   the descriptor's model name, not `"Soundcard"`, so a port list shows which radio is which.

## Alternatives considered

- **A device kind on `SoundcardSettings`.** Fewer types, one editor. Rejected: the port type would then own
  a network session, credentials, reconnection and a keepalive, none of which a soundcard port has any
  business with; and the discriminator would no longer describe the port's essential character.
- **A shared `IcomSessionManager` with soundcard ports referencing it.** Models "one radio, two ports
  (1200 and 9600)" elegantly. Rejected for now because one-mode-per-port already means a second port on the
  same radio is rare, and because it introduces a lifetime tier with no owner in the existing port model
  (the same problem ADR-0009 declines to solve for shared audio devices). Revisit if operators want two
  modes on one radio.
- **A separate Icom modem (`IcomModem : IAprsModem`) that embeds its own demodulator.** Rejected: it
  duplicates the entire DSP stack per transport, which is the failure the design stance exists to prevent.
- **Reuse `KissSettings` with a new transport ("icom-tcp").** Tempting — the shape looks right. Rejected
  because a KISS transport carries KISS frames, and the Icom protocol carries raw audio plus CI-V, not
  KISS. The similarity is superficial and the semantics are opposite: KISS hands framing to the device,
  Icom hands audio to the app.
- **Treat the radio as an APRS-IS-like network modem.** It is not IP-based APRS; it is an audio+control
  channel. Rejected.
- **Put the network transport under `Transports/Icom/` and reuse the port type across radios.** This is exactly
  what happens — the transport lives in `Transports/Icom/`, the port type stays `IcomSettings`. Accepted as
  a clarification, not an alternative.

## Consequences

- Positive: the soundcard port type stays about soundcards, and the Icom port type is about radios; each
  can grow without infecting the other.
- Positive: the modem, profiles, FX.25, DSP worker and capability reporting are reused unmodified — the
  whole point of the earlier milestones.
- Positive: a future Icom model is a descriptor (ADR-0021) plus a port, not a new code path.
- Negative: a fourth port type means a new discriminator, new entity rows, a new mapper branch, a new
  editor, new localization and a migration. That is the standard cost of a port type and it is paid once.
- Negative: TX timing fields are duplicated between `SoundcardSettings` and `IcomSettings`. Accepted
  deliberately; a shared base class would couple two port types through inheritance in a schema that is
  otherwise flat.
- Negative: credentials on a port type are a new pattern — `AprsIsSettings` already has a passcode, so the
  precedent exists, but the Icom case needs a *username* and a longer secret, and the mapper must protect
  both. ADR-0024 covers this.
- Neutral: `DependencyDirectionTests` is satisfied because all new types are plain data in `Configuration/`
  and `Transports/`, with no UI types.

## Revisit if

Operators want two ports on one radio, or the transport needs to be shared across port types (for example
if the USB link must serve both an Icom port and a serial CI-V accessory). Either would justify the shared
session manager that this ADR declines.
