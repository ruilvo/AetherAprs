<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0008: Per-port audio sessions replace global singletons

## Status

Accepted — 2026-11-29

## Context

`Factories/ServiceProviderFactory.cs` registers audio once for the process:

```csharp
services.AddSingleton<IAudioStreamService, NoOpAudioStreamService>();
services.AddSingleton<IAudioPlaybackService, NoOpAudioPlaybackService>();
services.AddSingleton<IPttService, NoOpPttService>();
```

`AetherAprs.Android/Application.cs` replaces them with `AudioStreamService`, `AudioPlaybackService` and
`PttService` (lines 66–68 of `OverrideCoreServices`), and additionally registers
`AudioRoutePlatformSource` (line 41) because it "observes AudioManager route/focus changes and feeds
the shared monitor".

`ModemFactory.CreateAfskModem` injects those same singletons into every `AfskModem`. The consequences
are structural, not cosmetic:

1. **One device for the whole app.** Two soundcard ports cannot exist; the second `StartCapture()` on
   the same `AudioRecord` either throws or silently interferes.
2. **No device choice.** Both Android implementations hardcode `SampleRate => 44100` and use
   `AudioSource.Mic` with no device selection. A USB audio interface or a headset cannot be chosen.
3. **No place for network audio.** An IC-705's network audio is a sample stream from a socket, not an
   `AudioRecord`. There is no interface it can implement that the modem would accept as "the audio".
4. **Lifetime mismatch.** The capture source is a process singleton, so `AfskModem.StopAsync` cannot
   release it — its own documentation says it does "not dispose the shared capture source". A port that
   stops still owns nothing, and a port that starts owns the whole app's audio.

Every planned milestone needs this changed: M2 needs device selection and two simultaneous ports, M6
needs a non-Android audio backend. It cannot be worked around, so it must be designed rather than
nibbled at.

## Decision

Replace the three singletons with **per-port sessions produced by a factory, from a device selection**.

The shape:

```csharp
// Enumeration (platform-provided, one per process)
public interface IAudioDeviceCatalog
{
    IReadOnlyList<AudioDeviceDescriptor> GetInputs();
    IReadOnlyList<AudioDeviceDescriptor> GetOutputs();
    AudioDeviceDescriptor? FindById(string deviceId);
}

public sealed record AudioDeviceDescriptor(
    string Id,                 // platform-opaque, stable for the session lifetime
    string DisplayName,        // already localized by the platform, or a caller-supplied label
    AudioDeviceKind Kind,      // BuiltIn | Usb | Bluetooth | Headset | Network
    int MaxInputChannels,
    int MaxOutputChannels,
    IReadOnlyList<int> SupportedSampleRates);

// Sessions (one pair per port)
public interface IAudioSessionFactory
{
    IAudioCaptureSession OpenInput(AudioDeviceDescriptor device, int sampleRate);
    IAudioPlaybackSession OpenOutput(AudioDeviceDescriptor device, int sampleRate);
}

public interface IAudioCaptureSession : IDisposable
{
    int SampleRate { get; }
    AudioDeviceDescriptor BoundDevice { get; }
    event EventHandler<ReadOnlyMemory<float>>? SamplesAvailable;
    void Start();
    void Stop();
}

public interface IAudioPlaybackSession : IDisposable
{
    int SampleRate { get; }
    AudioDeviceDescriptor BoundDevice { get; }
    Task PlayAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken = default);
}
```

Design rules, each deliberate:

1. **`BoundDevice` is not `RequestedDevice`.** The session reports what it actually bound to. This is
   the only defence against Android silently falling back to the built-in microphone while the app
   believes the operator chose USB — the failure mode that would make every capability decision wrong.
   The acceptance criterion for M2 depends on this property existing.
2. **Sessions are `IDisposable` and owned by the port.** `AfskModem` disposes what it opened. The
   "does not dispose the shared capture source" comment disappears because there is no shared source.
3. **Sample rate is requested, not assumed.** A device that cannot honour the request fails at open
   with a specific error, rather than silently resampling. Resampling is explicitly out of scope: it
   would hide exactly the device limitation ADR-0017 and ADR-0019 want visible.
4. **Samples are `ReadOnlyMemory<float>`.** Removes the per-block `float[]` allocation the current
   `event EventHandler<float[]>` forces, and matches what the DSP worker consumes (ADR-0011).
5. **The catalog is a singleton; the sessions are not.** Enumeration is process-wide and cheap;
   sessions are per port and must not be.
6. **`NoOp*` implementations remain** for headless hosts and `DesignData`, but they are registered as
   *sessions* returning a session that never produces samples, not as a fake device that looks real.
   `DesignData.cs` is allowed to violate `A010`–`A012` by design, so it keeps a plausible fake catalog
   with two devices for design-time preview.
7. **No UI types cross this boundary.** `AudioDeviceDescriptor` is a plain record in
   `Services/Platform/`, so `DependencyDirectionTests` is satisfied; the ViewModel maps it to a
   localized display string.
8. **The Android `AudioRoutePlatformSource` / `AudioTransmitGate` machinery stays**, but its role
   narrows to the *transmit* route gate (ADR-0012). It must not be the thing that decides which device a
   port captures from — a global route monitor changed under a port is the bug this ADR removes.

Composition root changes: `IAudioDeviceCatalog`, `IAudioSessionFactory` are new singletons;
`IAudioStreamService`, `IAudioPlaybackService`, `IPttService` are removed from the container.
`ModemFactory` takes the catalog, the session factory and the per-port keyer factory instead. This
must not break `ValidateOnBuild`/`ValidateScopes` — a missing registration fails at startup, which is
the intended safety net.

## Alternatives considered

- **Keep a singleton and add a device-id parameter to `StartCapture(string deviceId)`.** Smallest
  diff, and the architecture tests would not notice. Rejected: it does not solve two simultaneous
  ports (one instance, one capture) and it keeps a lifetime that no port can own. It also makes the
  ICM-705 impossible without special-casing the singleton.
- **Keep singletons but fan out to N subscribers, each with its own device selection.** Two ports
  wanting two different devices cannot be served by one capture instance. Rejected.
- **A single `IAudioService` per port resolved from a keyed DI registration.** Keyed services would work
  in .NET 11, but the lifetime would then be tied to the container's scope model rather than to the
  port's start/stop lifecycle, and the port database — not the container — decides how many ports exist.
  Rejected: ports are data, not registrations.
- **Resample everything to 48000 (or keep 44100) and hide rate differences.** Rejected as actively
  harmful: ADR-0017's refusal of 9600 below 44100 Hz requires knowing the true device rate, and an
  implicit resampler would make a USB interface look worse than it is or a device look better than it
  is, with no way to tell which.
- **Per-port `IServiceScope` with scoped audio services.** Plausible DI-wise, but scopes are created and
  destroyed by request-like boundaries and a radio port lives for hours; and `IPortSessionManager` would
  have to own scope lifetime, duplicating what a session object already does. Rejected.
- **Let the modem own an `AudioRecord` directly.** Couples the modem to Android, breaks
  `DependencyDirectionTests`, and makes the IC-705 backend impossible. Rejected.

## Consequences

- Positive: multiple ports on multiple devices become possible, which is the whole point.
- Positive: the IC-705 network transport (ADR-0020) implements the same two session interfaces and the
  modem is unchanged — one DSP stack, many backends, as the design stance requires.
- Positive: device state is per port, so starting one port cannot disturb another's audio.
- Positive: `BoundDevice` makes the "silently fell back to the microphone" failure detectable and
  testable.
- Negative: the largest refactor in the roadmap. It touches the composition root, Android platform
  services, `ModemFactory`, `PortSessionManager`, every AFSK test double and `DesignData`.
- Negative: `IAudioStreamService` and `IAudioPlaybackService` are referenced by tests that use
  `Substitute.For<...>`; those must move to the new interfaces, and a NSubstitute fake of an event
  with `ReadOnlyMemory<float>` needs a small helper to raise it.
- Negative: buffer ownership rules get stricter — a `ReadOnlyMemory<float>` whose backing array is
  reused is a use-after-overwrite bug. Rule: a session must not reuse a block's buffer until
  `SamplesAvailable` returns, and the DSP worker copies into its ring before returning (ADR-0011).
- Neutral: no persisted change.

Implementation note (T-037, 2026-12-04): `AndroidAudioSessionFactory` opens one
`AndroidAudioCaptureSession`/`AndroidAudioPlaybackSession` pair per port and `AfskModem` owns and
disposes both; the composition root registers `IAudioSessionFactory` instead of the three process
singletons, and `SoundcardSettings.DeviceId` is persisted and passed to the factory by `ModemFactory`.
`IAudioCaptureSession.BoundDevice` reports the `AudioRecord.RoutedDevice` the platform actually
routed to, and the acceptance test in `PortAudioSeamTests` asserts the session reports the requested
device. The Android catalog enumerates through `AudioManager.GetDevices`/`AudioDeviceInfo`.

## Revisit if

Android's `AudioDeviceInfo` proves unable to express a device that the operator actually needs — for
example a USB interface exposed only through a vendor driver the OS does not enumerate. At that point a
platform-specific extension to `AudioDeviceDescriptor` is added; the session interface stays.
