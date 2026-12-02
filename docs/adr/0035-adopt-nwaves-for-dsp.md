<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0035: Adopt NWaves for the modem's DSP primitives

## Status

Accepted — 2026-12-02

## Context

M1 replaces a fixed-grid demodulator with a real receiver: a matched filter that produces a per-sample
tone measure for the symbol-timing loop ([ADR-0002](0002-symbol-timing-recovery-with-dpll.md)), a
band-pass pre-filter and correlator ([ADR-0003](0003-band-pass-filtering-and-correlator.md)), carrier
offset estimation ([ADR-0004](0004-carrier-offset-estimation.md)), and a channel model that adds noise,
offset and sample-rate error to a synthesized signal (T-022). Later phases add a discriminator
(M4), G3RUH scrambling (M5) and a waterfall-quality spectrum is deliberately out of scope (ADR-0016).

Until T-017 every one of those primitives would have been hand-written inside `AfskDemodulator`:
the per-bit tone power was a loop of `cos`/`sin` products, and there was no filter, FFT, window,
resampler or noise generator anywhere in the solution (`Directory.Packages.props` had no DSP package).
T-017 made the cost concrete: a correct soft tone value needs four FIR filters with a windowed tone
kernel, and writing that by hand means writing (and testing) filter design, windowing and buffering
before the actual receiver work starts. The same cost repeats in every later milestone.

The decision is therefore not "a library versus no library" but "which DSP stack the modem uses for
the next six milestones". Adding one later means rewriting whatever was hand-rolled in the meantime,
so it is recorded here in the change that first needs it.

## Decision

Adopt **NWaves 0.9.6** as the single DSP library for the modem and the verification harness.

- FIR and IIR filtering, filter design, windows and buffering (T-017's matched tone kernels, T-018's
  band-pass pre-filter) go through NWaves.
- FFT, Goertzel and spectral helpers go through NWaves.
- Resampling and noise/waveform generation for the channel model (T-022) go through NWaves.
- The symbol-timing loop stays in-house: no DSP library provides symbol synchronisation, and
  `SymbolTimingLoop` is receiver logic, not a primitive.
- The version is pinned once in `Directory.Packages.props`; `AetherAprs/AetherAprs.csproj` carries a
  version-less `PackageReference`, like every other package in the repository.

The library is MIT-licensed, pure managed code targeting `netstandard2.0` and `net5.0`, so it runs on
Android without native binaries or a JNI boundary. MathNet.Numerics is not adopted: its filtering
lives in a separate, largely unmaintained package, which would mean two dependency decisions instead
of one.

## Alternatives considered

- **MathNet.Numerics** — mature linear algebra, but filtering moved to `MathNet.Filtering`, a separate
  package with little recent maintenance. Two packages, one of them stale, for one job.
- **FftSharp** — a small, good FFT wrapper, but FFT only. The filters would still be hand-rolled, so it
  solves a third of the problem.
- **A native/NDK DSP library** — best throughput, but adds an ABI per architecture, a build step and a
  JNI boundary to a feature whose sample budgets are tiny (44.1 kHz mono). Rejected on operational cost.
- **Hand-rolled primitives** — what T-017 started with. Every milestone would design its own filter,
  window and noise source, and none of them would be tested against a reference implementation.

## Consequences

- Positive: one DSP stack for M1 to M7; filter design, FFT and noise generation arrive tested; T-018,
  T-019 and T-022 become parameter work instead of primitive work; the receiver's custom logic (timing
  loop, NRZI, deframer) stays visible in this repository.
- Positive: MIT licence and pure managed code keep the APK free of extra native libraries.
- Negative: a new third-party dependency to keep current, and it must be verified under trimming and
  AOT on the Android head in the same way the other packages are.
- Negative: NWaves' public API is `float`-based, which is correct for audio but means the modem
  converts at its boundaries; the project's `Hertz`/`SampleRate` value objects remain the domain types.
- Negative: the library is community-maintained; a stall would leave the modem on a pinned version
  rather than block, because the receiver's own logic does not depend on its release cadence.

## Revisit if

- The per-sample filtering misses the real-time budget on the slowest supported device, in which case
  the matched filter moves to a hand-written, allocation-free kernel with a benchmark proving it.
- NWaves stops supporting the .NET version the solution targets, or its licence changes.
- T-022's channel model needs a waveform or impairment NWaves does not provide and a second library
  would be cheaper than a local implementation.
