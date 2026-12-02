<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Phase 2 — M2: Soundcard mode model and per-port audio

[Back to the roadmap](../ROADMAP.md)

## Phase 2 — M2: Soundcard mode model and per-port audio

**Goal.** Turn "the phone's microphone" into "a selectable audio device owned by this port", and turn
`AfskSettings` into a mode-carrying `SoundcardSettings`. This is the milestone that unblocks everything
else, including the Icom work.

**Why second.** M3, M4, M5 and M6 all need a per-port device and a mode profile. Doing it after any of
them means doing it twice.

**Risk.** This is the widest blast radius in the roadmap: it touches the composition root, the Android
platform layer, `ModemFactory`, `PortSessionManager` and most AFSK tests. Land it in the slices below,
green between each.

---

#### T-028 — Audio device descriptor and catalog

| | |
|---|---|
| Size | M |
| Depends on | T-012 |
| Closes | — |
| ADR | ADR-0010 |

**Files.** new `AetherAprs/Services/Audio/AudioDeviceDescriptor.cs`,
`AetherAprs/Services/Audio/IAudioDeviceCatalog.cs`,
`AetherAprs.Android/Services/Platform/AndroidAudioDeviceCatalog.cs`

**Do exactly this.**

1. `AudioDeviceDescriptor` — `sealed record` with `AudioDeviceId Id`, `string Label`,
   `AudioDeviceDirection Direction`, `SampleRate NativeSampleRate`, `int ChannelCount`,
   `bool IsDefault`. `AudioDeviceId` is a `readonly record struct` wrapping the platform id string —
   it exists so a device id cannot be confused with a port id.
2. `AudioDeviceDirection` — enum with explicit values `Input = 1`, `Output = 2`.
3. `IAudioDeviceCatalog` — `IReadOnlyList<AudioDeviceDescriptor> GetDevices(AudioDeviceDirection)` and
   `AudioDeviceDescriptor? Find(AudioDeviceId)`.
4. The Android implementation enumerates through `AudioManager.GetDevices` and `AudioDeviceInfo`. No
   bespoke USB audio stack (ADR-0010).
5. Register it in `ServiceProviderFactory`; the core gets a `NoOpAudioDeviceCatalog` returning empty.

**Write these tests first.** `AetherAprs.Tests/Services/Audio/AudioDeviceCatalogTests.cs`

- `TheNoOpCatalog_ReportsNoDevices` — the desktop/no-device case must be inert, not throwing.
- `ADescriptor_ReportsItsDirectionAndNativeRate` — the record's own contract.

**Done when.** Both tests pass; the catalog resolves through the container (composition walk, T-013).

---

#### T-029 — Per-port audio sessions

| | |
|---|---|
| Size | L |
| Depends on | T-028 |
| Closes | — |
| ADR | ADR-0008 |

**Files.** new `AetherAprs/Services/Audio/IAudioCaptureSession.cs`,
`IAudioPlaybackSession.cs`, `IAudioSessionFactory.cs`,
`AetherAprs.Android/Services/Platform/AndroidAudioSessionFactory.cs`,
`AetherAprs.Android/Services/Platform/AudioStreamService.cs`,
`AetherAprs.Android/Services/Platform/AudioPlaybackService.cs`

**Do exactly this.**

1. `IAudioCaptureSession : IAsyncDisposable` — `SampleRate SampleRate`, `int ChannelCount`,
   `ValueTask<int> ReadAsync(Memory<float>, CancellationToken)`, `AudioDeviceId BoundDevice`.
   `BoundDevice` is the device actually bound, not the one requested — the acceptance test depends on it.
2. `IAudioPlaybackSession : IAsyncDisposable` — the mirror.
3. `IAudioSessionFactory` — `Task<IAudioCaptureSession> OpenCaptureAsync(AudioDeviceSelection, CancellationToken)`
   and the playback equivalent.
4. Rewrite `AudioStreamService` and `AudioPlaybackService` as the session implementations. They keep
   `AudioRecord`/`AudioTrack`; they lose their `SampleRate => 44100` property and read the negotiated
   rate from the bound device.
5. Register the factory in `ServiceProviderFactory`, replacing the three process-wide singletons for the
   AFSK path only. `IPttService` stays until T-037.

**Write these tests first.** `AetherAprs.Tests/Services/Audio/AudioSessionFactoryTests.cs`

- `AClosedSession_CanBeDisposedTwice` — teardown idempotence.
- `OpeningAnUnknownDevice_FailsWithASpecificError` — not `NullReferenceException`.

**Done when.** Both tests pass; no production file reads `SampleRate => 44100`.

---

#### T-030 — Exclusive device lease

| | |
|---|---|
| Size | M |
| Depends on | T-029 |
| Closes | — |
| ADR | ADR-0009 |

**Files.** new `AetherAprs/Services/Audio/IAudioDeviceLeaseRegistry.cs`,
`AetherAprs/Services/Audio/AudioDeviceLeaseRegistry.cs`

**Do exactly this.**

1. `IAudioDeviceLeaseRegistry` — `bool TryAcquire(AudioDeviceId, Guid portId, out IAudioDeviceLease)`,
   `IAudioDeviceLease? FindHolder(AudioDeviceId)`, plus release on dispose.
2. `AudioDeviceLease` is `sealed` and `IDisposable`; disposal is idempotent and releases exactly once.
3. Registration is thread-safe (one `lock` around the dictionary; this is not a hot path).
4. The failure is a **domain result**, not an exception: `TryAcquire` returns false and the caller
   reports a localized message naming the device and the holding port.

**Write these tests first.** `AetherAprs.Tests/Services/Audio/AudioDeviceLeaseRegistryTests.cs`

- `TwoPortsOneDevice_TheSecondIsRefused` — and `FindHolder` names the first port.
- `AfterRelease_AnotherPortCanAcquire`.
- `DisposingTwice_ReleasesOnce` — a third acquisition must still succeed.

**Done when.** Three tests pass.

---

#### T-031 — The bounded sample ring

| | |
|---|---|
| Size | M |
| Depends on | T-012 |
| Closes | — |
| ADR | ADR-0011 |

**Files.** new `AetherAprs/Modems/SampleRing.cs`

**Do exactly this.**

1. `SampleRing` — a fixed-capacity ring of `float` blocks, `Channel.CreateBounded` **owned by this
   type** (satisfies `A007`), `FullMode = DropOldest`, `SingleReader`, `SingleWriter`.
2. Dropped blocks are counted in an `Interlocked` counter exposed as `long DroppedBlocks`, which the
   statistics snapshot reads.
3. `TryWrite(ReadOnlySpan<float>)` never blocks and never throws.

**Write these tests first.** `AetherAprs.Tests/Modems/SampleRingTests.cs`

- `Overflow_DropsTheOldestAndCounts` — write capacity + N; assert `DroppedBlocks == N` and the newest
  data is intact.
- `AConcurrentReaderAndWriter_NeitherThrows`.

**Done when.** Both tests pass; the type is the only `Channel.CreateBounded` under `Modems/`.

---

#### T-032 — Demodulation moves off the capture callback

| | |
|---|---|
| Size | L |
| Depends on | T-031 |
| Closes | — |
| ADR | ADR-0011 |

**Files.** new `AetherAprs/Modems/ModemDspWorker.cs`, `AetherAprs/Modems/Afsk/AfskModem.cs`

**Do exactly this.**

1. `ModemDspWorker : IAsyncDisposable` — one per port, started by the modem, reads from the
   `SampleRing` and runs the demodulator. Its loop is the pattern `SqliteRuntimeWriter.ProcessAsync`
   already uses (single owner, bounded channel, drain on stop).
2. `AfskModem` owns one. The capture callback only writes to the ring.
3. `DisposeAsync` completes the writer, drains, and awaits the worker — no `Task.Run` fire-and-forget.

**Write these tests first.** `AetherAprs.Tests///Seams/DspWorkerSeamTests.cs`

- `StoppingTheWorker_DrainsEveryQueuedBlock` — enqueue N, stop, assert all N were processed.
- `AStoppedWorker_RejectsNothingSilently` — a write after stop is counted, not swallowed.

**Done when.** Both tests pass; `grep` finds no demodulation call inside a capture callback.

---

#### T-033 — Per-port PTT keyer

| | |
|---|---|
| Size | M |
| Depends on | T-029 |
| Closes | — |
| ADR | ADR-0012 |

**Files.** new `AetherAprs/Services/Audio/IPttKeyer.cs`, `AetherAprs/Services/Audio/PttCapabilities.cs`,
`AetherAprs.Android/Services/Platform/AndroidPttKeyer.cs`

**Do exactly this.**

1. `PttCapabilities` — `sealed record` with `bool CanKey`, `PttMethod Method`
   (`enum { None = 0, SpeakerRouting = 1, Cat = 2, Serial = 3 }` — explicit values).
2. `IPttKeyer` — `PttCapabilities Capabilities`, `Task KeyAsync(CancellationToken)`,
   `Task UnkeyAsync(CancellationToken)`, `IAsyncDisposable`.
3. The Android implementation wraps today's speaker-routing logic. It is one instance per port, so two
   ports cannot fight over keying.
4. `AfskModem` takes an `IPttKeyer` instead of `IPttService`. Delete `IPttService` when its last caller
   is gone — the keyer is the replacement, not a wrapper (design stance 10).

**Write these tests first.** `AetherAprs.Tests/Services/Audio/PttKeyerTests.cs`

- `KeyingTwice_IsIdempotent`.
- `UnkeyWithoutKey_IsANoOp`.
- `EveryPttMethod_HasAnExplicitNumericValue`.

**Done when.** Three tests pass; `IPttService` is deleted or has zero production callers and a task
row explaining why it remains.

---

#### T-034 — Rename the port type and add the mode

| | |
|---|---|
| Size | L |
| Depends on | T-009, T-015 |
| Closes | C2-019 (remainder) |
| ADR | ADR-0006 |

**Files.** `AetherAprs/Configuration/AfskSettings.cs` → move to
`AetherAprs/Configuration/SoundcardSettings.cs`; `AetherAprs/Configuration/PortType.cs`;
`AetherAprs/Data/Mappers/PortRecordMapper.cs`; `AetherAprs/Data/Entities/PortRecord.cs`;
`AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs`

**Do exactly this.**

1. `AfskSettings` → `SoundcardSettings`, in a new file with the new name. Add `ModemMode Mode`
   (default `Bell202_1200`) and `Hertz TuneOffset` (default zero).
2. `PortType` gains **no** member: the storage discriminator stays `"afsk"`, because changing it would
   require a migration of every existing row for no user benefit. Add a comment in `PortRecordMapper`
   saying exactly that, so the mismatch is documented rather than surprising.
3. `PortRecordMapper` writes and reads `Mode` and `TuneOffset` and falls back to `Bell202_1200` with
   `ReportUnusable` for an unknown stored mode.
4. `AddEditPortViewModel` and the settings page show the mode dropdown, gated by
   `ModemCapabilities.SupportedModes` (T-020). It offers one option today and is ready for M4 and M5.

**Write these tests first.** Append to `PortTypeMappingTests`

- `AMissingMode_LoadsAsBell202_1200`.
- `AGarbageMode_LoadsAsBell202_1200AndIsReported` — `ReportUnusable` is called.
- `AnExistingAfskRow_LoadsAsAKissShapedPortWithItsTimings` — the "no user reconfigures" acceptance.

**Do not.** Do not change the `"afsk"` string. Do not add `Mode` to `PortType`.

**Done when.** The rename is complete with no `AfskSettings` symbol anywhere; three tests pass.

---

#### T-035 — The EF migration for M2

| | |
|---|---|
| Size | M |
| Depends on | T-034 |
| Closes | — |
| ADR | ADR-0006 |

**Files.** `AetherAprs/Data/Entities/PortRecord.cs`, a new migration under
`AetherAprs/Data/Migrations/`, `AetherAprs.Tests/Data/` migration tests

**Do exactly this.**

1. `dotnet tool restore`, then generate the migration with the pinned local `dotnet-ef`.
2. Add two nullable columns to the soundcard settings row: `Mode` (int, nullable) and
   `TuneOffsetHz` (int, nullable). Nullable is the point: an existing row has no value, and the mapper
   supplies the default.
3. **Review the generated file before applying it.** Confirm no table or column is dropped or renamed.
   If the generator proposes a drop, stop and report — that is the C7 condition.
4. Write a test that opens a database created at the previous migration, applies this one, and asserts
   every existing port still loads with `Bell202_1200`.

**Done when.** The migration is reviewed, the upgrade test passes, and the `.pre-migration.bak` path is
exercised by an existing test.

---

#### T-036 — Acceptance: two ports, one device; two devices, two ports

| | |
|---|---|
| Size | M |
| Depends on | T-028 … T-035 |
| Closes | — |
| ADR | ADR-0008, ADR-0009 |

**Files.** new `AetherAprs.Tests/Seams/PortAudioSeamTests.cs`

**Do exactly this.** Write the two acceptance criteria as seam tests:

1. `TwoPortsOnTheSameInputDevice_TheSecondFailsWithAMessageNamingBoth` — assert the localized string
   names the device label and the holding port.
2. `TwoPortsOnDifferentDevices_DecodeIndependently` — two scripted modems, two rings, assert neither
   starves the other (each decodes its own frames).
3. `TheSessionReportsTheDeviceItActuallyBound` — the falsification test from the roadmap's M2 note:
   if the bound device differs from the requested one, the test fails, because that makes per-port
   selection a lie.

**Done when.** Three tests pass, and (3) passes on a device. If (3) cannot pass, stop: that is the
milestone's falsification condition.

---

#### T-037 — M2 documentation and gate

| | |
|---|---|
| Size | S |
| Depends on | T-036 |

**Do exactly this.** `README.md` ports table: the AFSK row becomes "soundcard" and names modes. The
requirements section gains a note that a USB audio interface is how you get a wideband path. Record
the measured M2 gate in the commit body. Update ADR-0008/0009/0011/0012 consequences with what the
implementation actually did.

---

