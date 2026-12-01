<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0027: USB CI-V transport sharing the CI-V codec

## Status

Accepted — 2026-11-29

## Context

The IC-705 exposes CI-V over USB as well as over the network (and, on the radio, over a 3.5 mm jack). USB is
the wired alternative to the network transport: no network configuration, lower and more predictable latency, and the radio's
own USB audio interface carries audio in the same cable.

Two facts shape the Android implementation:

**The radio's own USB port is CDC-ACM.** It presents as a USB Communications Device Class / Abstract Control
Model serial device — a virtual COM port, usable with `UsbManager` plus bulk transfers and the standard CDC
class requests. No vendor driver is needed for the radio's own port.

**Third-party USB-serial cables are not CDC-ACM.** They use vendor chips — FTDI (FT232), Silicon Labs
(CP210x), Prolific (PL2303), CH340 — each with its own vendor/interface pair and its own control requests.
Android has no built-in driver for any of them, so supporting them means implementing each protocol's setup
and using bulk transfers.

The important architectural point is that **CI-V itself is the same** whichever transport carries it: the same
frames, the same BCD encoding, the same addresses, the same command set. Only the byte pipe differs. M6
already needs `IcomCivCodec` for the network serial channel, so M7 must not write a second CI-V implementation.

## Decision

**One `IIcomTransport` abstraction, a `IcomUsbTransport` implementation over a USB-serial device layer, and
the existing `IcomCivCodec` reused unchanged.**

Layering:

```
IcomUsbTransport  (IIcomTransport)
   ├── IUsbSerialDevice   — open/close, read/write bytes, timeouts, DTR/RTS
   │     ├── CdcAcmSerialDevice   (the radio's own port)
   │     ├── FtdiSerialDevice     (third-party cables)
   │     └── Cp210xSerialDevice   (third-party cables)
   └── IcomCivCodec (shared with network transport)
```

Rules:

1. **`IIcomTransport` is the seam.** `IcomControlCore` (ADR-0021) does not know whether it is talking to a
   socket or a serial port. The USB transport implements the same contract: send bytes, receive bytes, report
   state, apply timeouts. This is what makes ADR-0020's "one core, two links" real rather than nominal.
2. **CI-V framing is not duplicated.** `IcomCivCodec` encodes and decodes frames; the transport moves bytes.
   A CI-V frame over USB may use a different *delimiter or pacing* than over the network's serial channel
   (an echoing radio, a modem-control line requirement, a leading preamble), and those differences belong to
   the transport, expressed as framing options, not to a second codec.
3. **CDC-ACM first.** The radio's own port is the supported path. FTDI and CP210x are implemented because they
   are the common cables and the protocols are simple; PL2303 and CH340 are *not* implemented, and their
   absence is documented rather than silently unsupported.
4. **USB permission is handled explicitly.** `UsbManager.RequestPermission` produces a `PendingIntent`, which
   `A015` requires to be `Immutable`. Permission is requested at port start (and re-requested if the device
   was re-attached), not during discovery. A denial produces a specific localized error.
5. **Device attach/detach is observed.** `UsbManager`'s attach/detach broadcasts are registered for the port's
   lifetime so a pulled cable produces a clean state transition and automatic recovery on re-attach, rather
   than a hung session.
6. **A cable test precedes saving.** The settings page offers "Test connection", which opens the selected
   serial device, sends a benign CI-V read (frequency or model id), and reports one of: no device,
   permission denied, not a CI-V radio, wrong baud rate, success. That list is the reason the test exists —
   each failure has a different remedy.
7. **Baud rate is a descriptor default, not a user field.** CI-V over USB runs at the radio's fixed rate
   (typically 115200 on this generation, but descriptor-driven). Exposing it would be a setting nobody can
   answer; the cable test diagnoses a mismatch instead.
8. **No serial class names leak.** `A004`-style structural rule: no production file outside the USB transport
   package names `CdcAcmSerialDevice`, `FtdiSerialDevice` or `Cp210xSerialDevice`. Enforced by a source-text
   test.
9. **Transmit/receive does not block the UI.** Serial reads run on their own task with a timeout; a
   misbehaving device cannot freeze a page.

## Alternatives considered

- **USB CI-V through a third-party Android USB-serial library.** There are several (`usb-serial-for-android`
  being the best known). They are mature and would save the driver work. Rejected for now because it is a new
  dependency in a project whose DSP claims to be dependency-free and whose package versions are centrally
  pinned; and because the CDC-ACM path for the radio's own port needs almost no code. Revisit if FTDI/CP210x
  support proves worth the maintenance burden — the abstraction makes swapping it in straightforward.
- **CDC-ACM only.** Smallest scope, covers the radio's own USB port, excludes third-party cables. Attractive
  and genuinely sufficient for the stated use case. Rejected because cables are common enough that "your
  cable is not supported" would be a frequent answer; the two extra protocols are small.
- **A second CI-V implementation for USB.** Rejected by construction: CI-V is transport-independent and
  duplicating it guarantees drift.
- **Treat the USB serial link as a KISS transport.** It is not — it carries CI-V, not KISS frames. Rejected.
- **Bluetooth SPP as an alternative serial path.** The IC-705 does not expose CI-V over Bluetooth Classic SPP
  for this purpose, and Bluetooth audio is not available either (audio is over the network and USB). Rejected.
- **Require an OTG adapter with a specific hub/chipset.** Would narrow compatibility to make the driver work
  easier. Rejected as user-hostile.

## Consequences

- Positive: wired operation with lower latency and no network setup, reusing the whole control core.
- Positive: the cable test turns the four common failure modes into four actionable messages.
- Positive: the "no serial class outside the transport" test keeps the USB driver from leaking into the modem
  or the core.
- Negative: three serial device implementations to write and test against simulated endpoints (no hardware in
  CI). The CDC-ACM one is small; the vendor ones are protocol-plumbing with no algorithm, which is the good
  kind of code to have to write.
- Negative: USB permission and detach handling is fiddly and firmware-dependent; it is the part most likely to
  produce intermittent bug reports.
- Negative: not supporting PL2303/CH340 means some cables fail. Documented; the error message names the
  unsupported chip if it can be identified from the USB descriptor.
- Neutral: no persisted change beyond the `IcomUsbLinkSettings` derivation (ADR-0028).

## Revisit if

Operators predominantly use third-party cables (in which case adding PL2303/CH340, or adopting a serial
library, becomes worth it), or if the radio's CDC-ACM implementation turns out to need a vendor-specific
claim rather than the standard class driver — which would be discovered by the cable test in M7 and would
change the driver layer, not the architecture.
