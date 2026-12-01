<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0028: USB audio only through OS device selection

## Status

Accepted — 2026-11-29

## Context

The IC-705's USB connection carries audio as well as CI-V: it presents a class-compliant USB audio interface
alongside the CDC-ACM serial port. So M7 needs audio from a USB device, and 9600 baud (ADR-0018, ADR-0017)
needs a wideband path, which a USB interface is the most likely way to get on a phone.

The question is whether the app implements USB audio itself.

It cannot, with public Android APIs. USB audio class streaming uses **isochronous** transfers. Android's
public `UsbDeviceConnection` supports bulk and interrupt transfers; there is no public isochronous transfer
API. Claiming the audio interface from Android's own audio driver would also silence every other app and is
not a supported operation for a normal app. Any claim that an app "supports USB audio" on modern Android is
therefore either using the OS driver or shipping something that requires a rooted device.

What *does* exist is exactly what is needed: Android's own USB audio driver enumerates class-compliant
interfaces as `AudioDeviceInfo` entries of type `Type.UsbDevice` or `Type.UsbHeadset`, and a stream binds to
one with `AudioRecord.SetPreferredDevice` / `AudioTrack.SetPreferredDevice`. That is ADR-0008's mechanism and
ADR-0010's enumeration.

So the honest form of "USB audio support" is: the OS routes it, and the app selects it explicitly per port.

## Decision

**USB audio is delivered exclusively through OS-enumerated device selection. No custom USB audio stack, no
isochronous transfers, no interface claiming.**

Rules:

1. **An Icom USB link's audio settings are ordinary device selections** — two `AudioDeviceSelection` values
   (input, output) referencing `AudioDeviceDescriptor` entries from `IAudioDeviceCatalog` (ADR-0008,
   ADR-0010). The `IcomUsbLinkSettings` therefore contains serial device selection *plus* the two audio
   selections, and nothing about audio formats.
2. **The device list shows USB audio devices with their advertised rates**, so the operator can see whether
   the interface offers 44100/48000 before committing (ADR-0017).
3. **`BoundDevice` verification still applies.** If the OS binds a different device than requested, the
   session reports it and the port shows a warning — this is more likely with USB than with built-in audio,
   because the OS may re-route when the analysis order changes.
4. **Detach is handled.** Pulling the USB cable removes both the serial device and the audio devices; the port
   transitions to a disconnected state with a specific message, and recovers when it is re-attached.
5. **No audio-format negotiation by the app.** The requested sample rate comes from the profile; whether the
   interface honours it is the interface's business, and failure to open is reported, not worked around
   (ADR-0008's no-resampling rule).
6. **Room remains for a future wideband path.** Nothing here forecloses a class-compliant interface attached
   via a USB-C hub or a powered dock; it just does not implement drivers for them.
7. **Documentation states the shape plainly**: "USB audio is provided by Android's audio system; the app
   selects the device." This prevents an expectation that the app can resurrect an unsupported interface.

## Alternatives considered

- **A custom USB audio stack with isochronous transfers.** Not possible with public APIs, as above. Rejected
  factually rather than on preference — recorded explicitly because it is the first thing a reader will
  wonder about.
- **JNI into a native USB audio library.** Would require the library to use `libusb` with its own
  isochronous support, which on Android requires USB host access that the app does not have without
  claiming interfaces from the OS driver — plus it would break other apps' audio and add native code to a
  project that advertises "no native DSP dependency". Rejected.
- **Record over the USB interface but play back through the phone speaker.** A partial path that would make
  9600 receive-only in practice. Rejected as an arbitrary limitation; the device selection already covers
  both directions independently, so the operator can choose that combination if they want it (ADR-0009's
  per-direction leases make it possible).
- **Only support the radio's USB audio, not generic interfaces.** The OS does not distinguish; an
  `AudioDeviceInfo` is an `AudioDeviceInfo`. Rejected as an artificial restriction.
- **Insist on 48000 Hz for USB audio.** Would refuse interfaces that only do 44100, which are common and
  perfectly capable. Rejected by ADR-0017's floor.

## Consequences

- Positive: USB audio works with zero audio-driver code, on any class-compliant interface the OS supports.
- Positive: the same device-selection UI, the same leases, the same `BoundDevice` checks — one mechanism for
  built-in, USB and headset audio.
- Positive: no native code, so the "written in C# with no native DSP dependency" claim in `README.md` survives
  intact.
- Negative: an interface the OS does not enumerate (a vendor driver, or a device Android classifies
  unexpectedly) cannot be used, and the app can do nothing about it. Documented.
- Negative: the operator must know that a USB audio device appears in the list as a device, not as a "radio
  connection" — a UI-explanation cost, mitigated by labelling the device kind.
- Negative: two independent selections (radio audio vs CI-V serial) could be mismatched by an operator, e.g.
  selecting an unrelated USB audio interface alongside the radio's serial port. That is a legal
  configuration (a different interface is a legitimate choice), so it is permitted; the cable test covers
  CI-V, and audio is verified by whether frames decode.
- Neutral: no persisted change beyond the audio selections inside `IcomUsbLinkSettings`.

## Revisit if

Android adds public isochronous USB transfer support, or if a widely used interface turns out not to be
enumerated and the only remedy is a driver. Neither is expected; both would be a new ADR, not a change to
this one.
