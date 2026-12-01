<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0010: Audio device enumeration through `AudioDeviceInfo`

## Status

Accepted — 2026-11-29

## Context

ADR-0008 needs to enumerate audio devices and bind a stream to a chosen one. Two entirely different
approaches are available on Android 13 (API 33), the app's minimum.

**Approach A — OS enumeration and binding.** `AudioManager.GetDevices(GetDevicesTargets.Inputs | Outputs)`
returns `AudioDeviceInfo[]` with `Id`, `ProductName`, `Type` (`Type.UsbDevice`, `Type.UsbHeadset`,
`Type.BuiltinMic`, `Type.BuiltinSpeaker`, `Type.BluetoothA2dp`, `Type.BluetoothSco`, `Type.WiredHeadset`,
`Type.Telephony`, …) and `GetSampleRates()`. A stream is bound with `AudioRecord.SetPreferredDevice(info)`
or `AudioTrack.SetPreferredDevice(info)` before `Start`. The OS's own USB audio driver handles
class-compliant interfaces.

**Approach B — a custom USB audio stack.** Open the USB device with `UsbManager`, claim the audio
interface, and stream isochronous endpoints ourselves. This is what a Linux host does with ALSA/`snd-usb-audio`.

Approach B is not viable. Android's public `UsbDeviceConnection` API supports bulk and interrupt
transfers; isochronous transfer is not exposed. USB audio class streaming is isochronous. Any library
that appears to do this either delegates to the OS driver or ships a kernel module, neither of which an
app can do. Claiming the interface would also detach the OS driver, silencing every other app.

There is a real caveat with Approach A: `SetPreferredDevice` is a *preference*, and `AudioRecord` may
bind to a different device if the requested one is unavailable, and `AudioDeviceInfo` ids are not stable
across reboots or re-plugs. This must be designed for, not wished away.

## Decision

Enumerate and bind through the OS. Specifically:

1. `AndroidAudioDeviceCatalog : IAudioDeviceCatalog` wraps `AudioManager` and maps each `AudioDeviceInfo`
   to an `AudioDeviceDescriptor`. It filters to device types that can plausibly carry APRS audio —
   built-in mic/speaker, USB device, USB headset, wired headset, Bluetooth SCO (for completeness, with a
   warning that it is voice-band) — and excludes telephony and unclassified types.
2. **Device identity is a composite, not an id.** `AudioDeviceDescriptor.Id` is composed of
   `Type` + `ProductName` + a hash of `GetSampleRates()` + an occurrence index, so it survives a reboot
   where the numeric id changes. Numeric ids are used only within a single enumeration, never persisted.
3. **Persisted device selection is fuzzy-matched.** The port stores the composite id and the product
   name. On load, the catalog resolves exact id → exact match; failing that, `Type` + `ProductName`
   → single match; failing that, the port reports "audio device not present" and refuses to start until
   the operator picks a device again. It must never silently fall back to the default device — that is the
   failure mode that makes every capability decision (ADR-0005, ADR-0017) wrong.
4. **`BoundDevice` is read from `AudioRecord.RoutedDevice` / `AudioTrack.RoutedDevice` after start**, not
   from the request. If it differs from the request, the session reports the mismatch and `ModemStatistics`
   carries it as a warning. This is the concrete verification behind ADR-0008's rule.
5. **Requested sample rate comes from the profile's `MinimumSampleRate` and the device's advertised list.**
   Where the device advertises rates, choose the profile's preferred rate if present (44100 or 48000),
   otherwise the highest advertised. Where a device advertises nothing, attempt 44100 and let the open
   fail loudly if it cannot.
6. **No resampling.** If the device will not open at the chosen rate, the port fails with a specific,
   localized message. Resampling would erase the exact information ADR-0017 and ADR-0019 depend on.
7. **Bluetooth devices are enumerated but labelled.** SCO audio is 8 kHz narrowband and A2DP has
   lossy codecs and latency; both are unusable for 1200 baud AFSK in practice. They are listed so an
   operator can see why, with a localized note, and are excluded from the 9600 mode by ADR-0017.
8. **The catalog is cheap and re-enumerable.** Device hot-plug is real (a USB interface plugged in
   mid-session). `GetInputs()`/`GetOutputs()` re-enumerate each call; no caching. The settings page
   refreshes on demand.

Android implementation notes that the code must respect: `AudioSource.Mic` (the current code's choice)
routes through the voice-processing path on many devices and may apply AGC or noise suppression that
destroys AFSK; `AudioSource.Unprocessed` (API 24+) is the correct source for a modem, falling back to
`Mic` when unavailable. This is a behaviour change worth its own test.

## Alternatives considered

- **Custom USB audio stack.** Rejected above; not implementable with public Android APIs.
- **Rely on Android's automatic routing and offer no selection.** This is the status quo
  (`AudioSource.Mic`, no device parameter) and it is why the current app cannot use a USB interface
  deliberately. Rejected by ADR-0008's requirement.
- **Persist the numeric `AudioDeviceInfo.Id`.** Simplest to write, and wrong after a reboot or re-plug.
  Rejected; the composite identity exists precisely because of this.
- **Cache the device list.** Avoids a re-enumeration per settings-page open. Rejected: hot-plug is common
  and a stale list causes worse bugs than a millisecond of enumeration.
- **Open a `AudioRecord` per advertised sample rate and compare, to find the truly supported rate.**
  Tempting and too invasive — opening a device can disturb another port's capture. Rejected: trust the
  advertisement, fail loudly on open, report `RoutedDevice` and the negotiated rate.
- **Use `AudioSource.VoiceCommunication`** to match the existing speaker-mic PTT behaviour. Rejected:
  it engages voice processing, which is an anti-feature for a modem.

## Consequences

- Positive: a USB interface or headset becomes selectable, which is the practical route to a wideband
  path for 9600 (ADR-0019) without writing a driver.
- Positive: `RoutedDevice` reporting turns the silent-fallback failure into an observable fact.
- Positive: the catalog has no dependency on the DSP layer, so it is testable with a fake `IAudioDeviceCatalog`
  and the Android mapping is a thin, separately testable class.
- Negative: composite identity means a device that changes its advertised rate list (a driver update, a
  different USB mode) is treated as a new device and needs re-selection. Documented in the failure message.
- Negative: `AudioSource.Unprocessed` is not universally supported; the fallback to `Mic` reintroduces
  the AGC risk on some devices, which can only be discovered by measurement. This is a real limitation,
  not a solved problem.
- Negative: enumerating Bluetooth devices that do not work is a UI wart, mitigated by the label.
- Neutral: `AudioManager` calls are Android-only, so the catalog is registered in
  `RegisterPlatformServices` and the core registration is a no-device fake, consistent with how
  `AudioStreamService` is replaced today.

## Revisit if

A target device exposes a USB interface whose input cannot be selected through `SetPreferredDevice` (some
vendor drivers route it as a "communication" device Android treats specially). The answer would be a
platform quirk table keyed by `Type` + `ProductName`, not a new audio stack.
