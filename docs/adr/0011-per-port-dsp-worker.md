<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0011: Per-port DSP worker with a bounded sample ring

## Status

Accepted — 2026-11-29

## Context

Today `AfskModem.OnSamplesAvailable` decodes inline on the capture callback:

```csharp
OnSamplesAvailable(...) => _demodulator.Process(samples)  // then Ax25Parser per frame
```

That is affordable because the current demodulator is a per-bit DFT at 44100 Hz — a few multiplies per
sample, and the callback is not the audio HAL's highest-priority thread. It stops being affordable in
this roadmap:

- **9600 baud** (ADR-0018) runs a matched filter and a slicer per sample at 44100–48000 Hz — an order of
  magnitude more arithmetic than the 1200-baud correlator.
- **Multiple ports** (ADR-0008) each add their own load to the same device.
- **FX.25** (ADR-0013) adds Reed–Solomon decoding, which is bursty: a single frame's RS decode can take
  milliseconds, and doing it inside a callback that must return in single-digit milliseconds causes
  audio dropouts that corrupt the *next* frame.
- **Network audio** (ADR-0020) delivers samples on a socket thread with its own timing; doing DSP there
  competes with keepalive and control traffic.

An audio callback that blocks causes the HAL to drop samples. Dropped samples break the timing loop
(ADR-0002) mid-frame, which is worse than not decoding at all.

## Decision

Move demodulation off the capture callback onto a **per-port DSP worker** fed by a **bounded ring buffer
with a counted drop policy**.

Structure:

```
capture session thread ──► SampleRing (bounded, single producer) ──► ModemDspWorker (own task) ──► demodulator ──► parser
```

Rules:

1. **The callback does one thing: copy into the ring.** No filtering, no correlator, no parsing, no
   logging. The callback's budget is a `memcpy`.
2. **The ring is bounded and sized in blocks, not samples.** Capacity is small — on the order of
   4–8 blocks of ~20–50 ms audio — so that worst-case latency stays under a second and a stalled worker
   is detected fast. This is the `Channel.CreateBounded` situation `A007` covers, so it lives in the
   worker's own file, which owns both the consumer and the drop policy.
3. **Overflow drops the oldest block and increments a counter.** Dropping the newest would imply unbounded
   lag; dropping the oldest keeps the decoder near real time. `ModemStatistics.DroppedBlocks` exposes the
   count, and the port detail page shows it. A drop also resets the timing loop and the frame in progress,
   because a partial frame with a hole in it must not be presented as decodable.
4. **The worker is a plain `Task` with a `CancellationToken`, not a dedicated thread.** No `Thread`.
   Static analysis and testability both favour `Task`; no real-time guarantee exists on Android anyway.
5. **Back-pressure is not used.** Blocking the producer would block the audio callback, which is the one
   thing that must not happen. Counting and dropping is the correct policy for live audio.
6. **`ReadOnlyMemory<float>` blocks are copied, not retained.** ADR-0008's rule: a session may reuse its
   buffer once `SamplesAvailable` returns, so the copy into the ring is mandatory and is the reason the
   ring stores `float[]` rather than a reference to the producer's array.
7. **Ordering and thread-affinity of the output.** Frames leave the worker as `PacketReceived` events, as
   today; the existing `PortSessionManager` marshalling (ADR-0011's consumer) is unchanged, so
   `A002` (no `Dispatcher.UIThread` outside `Services/UI/`) still holds.
8. **A flush path is preserved.** The current `AfskDemodulator.Flush()` exists to finalise a trailing
   partial bit. The worker calls it when the port stops and when a drop occurs.
9. **`IPortTransmitPolicy`/transmit path is untouched.** Transmit is synchronous playback
   (`PlayAsync`) and does not need a worker; the modulator runs once per frame on the send path.

## Alternatives considered

- **Keep decoding inline.** Zero new machinery and no added latency. Rejected: a 9600 matched filter plus
  RS decode inside an audio callback will drop samples, and the resulting failures are intermittent and
  almost impossible to attribute.
- **One shared DSP scheduler thread multiplexing all ports.** Fewest threads, and CPU is not the scarce
  resource on a modern phone (threads are). Rejected because one slow port then delays every other port's
  decode, converting one bad channel into a global problem. A thread per port is cheap and isolates
  failure.
- **Unbounded queue.** Never drops. Rejected: a stalled port would grow memory unboundedly and decode
  minutes-old audio into the network, which is worse than dropping.
- **A real-time audio thread with priority (`Android.OS.Process.SetThreadPriority(Audio)`).** Reasonable
  and can be layered on later; it does not change the structure. Not chosen now because priority
  juggling without measurement is superstition, and the ring buffer already removes the deadline.
- **Decode in the session and publish frames only.** Pushes the problem into the platform layer and puts
  DSP in `AetherAprs.Android`, which `DependencyDirectionTests` and the whole layering forbid.

## Consequences

- Positive: the audio callback stays trivial, so the HAL never starves the app.
- Positive: a bursty RS decode cannot corrupt the next frame's timing.
- Positive: `DroppedBlocks` makes an overloaded device visible instead of mysterious.
- Negative: one more thread per port and one more buffer. Bounded and small.
- Negative: latency grows by the ring's depth. At 4 blocks of 20 ms that is 80 ms, which is acceptable for
  APRS but must be accounted for in the tuning-indicator UI (the indicator lags the audio slightly).
- Negative: a new failure mode — a worker that dies silently would leave a port that appears started but
  decodes nothing. Mitigated by catching worker exceptions, logging them once, raising `ReceiveError`, and
  surfacing worker health in `ModemStatistics`.
- Neutral: `A007` compliance is a design input here, not an afterthought — the ring and its drop policy
  live in the same file so the architecture test's intent is satisfied, not merely its pattern.

Implementation note (T-037, 2026-12-04): `SampleRing` owns the `Channel.CreateBounded` instance and
counts `DroppedBlocks`; `ModemDspWorker` runs the decode loop on one `Task` and `StopAsync` closes
the ring, drains the queued blocks and awaits the loop. `AfskModem.CaptureLoopAsync` only reads the
device and calls `SampleRing.TryWrite`; `ProcessBlock` (demodulate → parse → `PacketReceived`) runs on
the worker. `DspWorkerSeamTests` asserts every queued block is processed on stop and that a write after
stop is counted as a drop.

## Revisit if

Measurements show the ring depth is wrong for real traffic (too deep: tuning UI lags annoyingly; too
shallow: drops at brief CPU contention). Depth is a constant tuned by the `DroppedBlocks` statistic, and
the change is a one-line adjustment — but only with a recorded measurement on a real device, as with all
tuning constants in this roadmap.
