<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0009: Exclusive lease per audio device

## Status

Accepted — 2026-11-29

## Context

Once ports can choose devices (ADR-0008), two ports can choose the same one. That is not hypothetical:
an operator with one receiver running 1200 baud APRS and a beacon on 300 baud would naturally want both
ports on the same audio input, and a mistaken configuration would do the same by accident.

Three behaviours are possible:

1. **Exclusive** — the second port refuses to open, naming the holder.
2. **Shared** — one capture fans out to both ports, each decoding with its own profile.
3. **Platform decides** — attempt shared, fall back to exclusive.

Android itself is inconsistent here: `AudioRecord` from two processes on the same device often works,
and in one process two `AudioRecord` instances on the same device usually work but double the CPU and
can fight over the audio HAL's buffer. Neither behaviour is contractual.

A subtle interaction matters: `AudioRecord` in exclusive-offload mode, `AudioSource.Mic` with the
speakerphone route (which `PttService.Engage()` enables), and Android's own audio-focus rules mean that
whether a second capture succeeds can depend on whether a transmit is in progress. A design that relies
on "it usually works" would fail during exactly the operation that matters.

## Decision

**Exclusive lease per device, enforced by a registry, with an explicit error naming the holder.**

```csharp
public interface IAudioDeviceRegistry
{
    AudioDeviceLease Acquire(AudioDeviceDescriptor device, Guid portId);
    bool TryAcquire(AudioDeviceDescriptor device, Guid portId, out AudioDeviceLease lease, out AudioDeviceConflict? conflict);
    void Release(Guid portId);
    IReadOnlyList<AudioDeviceLease> Snapshot();
}
```

Rules:

1. **The lease is per `(device, direction)`** — an input lease and an output lease are independent, so
   a port can capture from a USB interface while playing through the speaker, and a second port can
   play through that speaker too if the platform allows it. Directional granularity matches the real
   constraint; device-wide locking would forbid legitimate combinations.
2. **The lease is held by a port id, not by the modem.** `PortSessionManager` owns the lifetime, because
   it already owns start/stop ordering and is allowed to hold modems (`A004`/`A005`). A modem that
   crashes cannot leak a lease.
3. **Conflict is a typed result, not an exception.** `AudioDeviceConflict` carries the holding port id
   and name so the UI can say *which* port has the device. A bare `InvalidOperationException` would
   force the UI to guess.
4. **Release is idempotent and happens on every exit path** — stop, failure during start, disposal,
   app shutdown. The registry is also cleared wholesale on shutdown, because a leaked lease that
   survives a restart is a support call that cannot be reproduced.
5. **The registry never holds a session, only an identity.** It does not open devices itself; that keeps
   it testable with no Android dependency and keeps the failure mode ("port B cannot start") separate
   from the mechanism ("the HAL refused").
6. **Sharing is not silently emulated.** If two ports want one device, the answer is a second port is
   refused — not "we opened it twice and hoped". The operator who genuinely wants both modes on one
   receiver gets a clear limitation and a future feature request, not a mystery: it is better to be
   told than to have two ports both partially decode because they are stealing each other's buffers.

## Alternatives considered

- **Shared capture with fan-out.** Strictly more capable: one receiver, two modes, no wasted CPU. It is
  the better product answer *eventually*. Rejected for now because it needs an owner for a shared
  session that outlives any single port — a new lifetime tier between "port" and "process" — and
  because this roadmap's one-mode-per-port decision (below) makes the common case not need it. Recorded
  as a deliberate future option, not as an oversight.
- **No registry; let the platform fail.** Rejected: the failure arrives at `StartCapture()` as an
  opaque Android error, possibly only when a transmit starts, and the user sees "port failed" with no
  cause. Naming the conflicting port is nearly free and turns a support case into a sentence.
- **Device-wide exclusive lock.** Simpler (one key per device) and forbids capturing from the speaker
  output device (which some devices expose bidirectionally). Rejected as over-broad.
- **Reference counting instead of leases.** A count answers "is it in use" but not "who is using it", and
  the whole value here is naming the holder. Rejected.
- **Parallel decoders in one port** (the alternative to one-mode-per-port). That choice was made
  separately: one mode per port, a second mode means a second port. Given that, sharing becomes
  unnecessary for the common case and the exclusive lease is the right first answer.

## Consequences

- Positive: a misconfiguration produces a precise message instead of an ambiguous audio failure.
- Positive: the lease registry is trivial to unit test (no Android), so the "two ports, one device"
  case is covered in `AetherAprs.Tests` without a device.
- Positive: lifetime bugs become visible — `Snapshot()` in diagnostics shows any lease held by a port
  that is not running.
- Negative: an operator cannot run 1200 and 300 on one receiver, which is a real limitation. It is
  documented in the roadmap's out-of-scope reasoning and in the settings page's conflict message.
- Negative: `PortSessionManager` gains a responsibility it did not have. It is the correct owner (it
  already sequences port starts and holds modems) but it is the file most likely to grow into a god
  object; the registry is therefore a separate injected collaborator, not a dictionary inside it.
- Neutral: no persisted change. Leases are runtime state.

Implementation note (T-037, 2026-12-04): `AudioDeviceLeaseRegistry` is a singleton in the composition
root and `PortSessionManager` takes a lease per AFSK port before it builds the modem, keyed by the
port's `SoundcardSettings.DeviceId`. A refused acquisition returns `PortSessionStartResult.Failed`
with an `AudioDeviceUnavailableException` whose message is `Strings.Format("DeviceInUseByPort", …)`,
naming the holding port and the device; the lease is released on stop, on a failed start (including a
cancelled connect) and on manager disposal, and `AudioDeviceLease.Dispose` is idempotent so a late
dispose cannot free another port's claim. `TestSessionManager` wires the real registry into the test
manager, and `PortAudioSeamTests` and `AudioDeviceLeaseRegistryTests` cover the refusal, release and
double-dispose paths.

## Revisit if

Operators ask for two modes on one receiver often enough that a shared-session owner is worth building.
The design that supersedes this one introduces a `ISharedCaptureSession` keyed by device, with ports
subscribing; this ADR's registry then becomes the thing that hands out shared leases rather than
exclusive ones.
