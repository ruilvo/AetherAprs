<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# AetherAprs Roadmap — Modem Modes, Receiver Robustness and Icom Integration

| Field | Value |
|---|---|
| Status | Proposed |
| Date | 2026-11-29 |
| Author | Rui Oliveira |
| Scope | Seven milestones, M1–M7 |
| Decisions | 30 ADRs in `docs/adr/` |
| Supersedes | Nothing (first roadmap) |

This document is the implementation guide for the next phase of AetherAprs. It is written to be
read by whoever writes the code, including a future maintainer who has none of this context. Every
milestone states what is built, why it is ordered there, how it is proven, and what would make us
abandon it.

Read it with `docs/adr/` open. The roadmap sequences the work; the ADRs hold the reasoning and the
irreversible choices. Where the roadmap says "see ADR-0011", the detail lives there and is not
repeated here.

---

## 1. Current state, as verified

These facts were read from the production source, not assumed. They are the starting line and they
constrain every milestone below.

### 1.1 The AFSK stack

| File | What it is | What it cannot do |
|---|---|---|
| `AetherAprs/Modems/Afsk/AfskModulator.cs` | `static class` with `MarkFrequencyHz = 1200.0`, `SpaceFrequencyHz = 2200.0`, `BaudRate = 1200` all as `const`; one `Modulate(ReadOnlySpan<byte> bits, int sampleRate, double amplitude)` | No mode, no baud, no deviation, no tone pair, no TX level |
| `AetherAprs/Modems/Afsk/AfskDemodulator.cs` | Fixed sample grid: `_samplesPerBit = (double)sampleRate / AfskModulator.BaudRate`, per-bit DFT, NRZI decode | No timing recovery, no filtering, no AFC, no tuning indication. Its own XML comment says: "A PLL for real-world sample-clock drift is a later slice." |
| `AetherAprs/Modems/Afsk/HdlcFramer.cs` | `HdlcFramer` + `HdlcDeframer`: flag `0x7E`, CRC-16/X.25 reflected (`0x8408`, init `0xFFFF`, residue `0xF0B8`) | Nothing mode-specific — this layer is baud-agnostic and reusable as-is |
| `AetherAprs/Modems/Afsk/AfskModem.cs` | `IAprsModem`: PTT keying, TX delay/tail, slottime + persist, TX hold-off, RX pipeline to `Ax25Parser` | Takes global singleton audio and PTT; no mode concept |

The demodulator today decodes only a signal produced by this project's own modulator. Against a
real radio with sample-clock drift, a carrier offset or band noise it is untested and expected to
be poor. That is the single most important sentence in this document, because it means "add more
modes" without M1 would multiply a fragile decoder by four.

### 1.2 The port model

`PortConfig.TypeSettings` is a polymorphic `IPortTypeSettings` with three derivations — `AprsIsSettings`
(`"aprs-is"`), `KissSettings` (`"kiss"`), `AfskSettings` (`"afsk"`) — persisted flattened by
`Data/Mappers/PortRecordMapper.cs` into per-type rows, with defensive clamping (`ClampNonNegative`,
`ClampPersist`), unknown-PTT-mode fallback and `ReportUnusable(...)` when a stored port cannot be
interpreted at all.

`AfskSettings` holds exactly five values: `PttMode`, `TxDelayMs`, `TxTailMs`, `SlotTimeMs`, `Persist`.
There is no mode, baud, tone pair, deviation or tuning field.

`IAprsModem` has no capability query. Nothing in the system can ask a port what it supports, so no
UI can hide an impossible choice.

### 1.3 Audio and PTT — the blocking constraint

`IAudioStreamService`, `IAudioPlaybackService` and `IPttService` are registered **once, process-wide**
in `Factories/ServiceProviderFactory.cs` (`NoOp*` in core; Android replaces them with
`AudioStreamService`, `AudioPlaybackService`, `PttService`). `ModemFactory.CreateAfskModem` injects
those same singletons into every `AfskModem`.

Consequences today:

- Two AFSK ports cannot coexist; they fight over one capture device.
- There is nowhere to plug in per-port audio: a networked IC-705, a USB interface, or a second
  soundcard.
- `PttService` keys the transmitter by toggling Android's speaker-mic routing. It is not CAT and it
  is not per-radio.
- Both Android implementations hardcode `SampleRate => 44100`.

### 1.4 Everything else

`9600` appears nowhere in production code. There is no G3RUH, no scrambler, no FX.25, no Reed–Solomon,
no CI-V, no network session, no DSP or serial-port package in `Directory.Packages.props`. Test sample
rate is 48000; production is 44100. `AetherAprs.Tests` is xUnit v3 on Microsoft.Testing.Platform;
`AetherAprs.Android.Tests` no longer exists.

---

## 2. Constraints that cannot be traded

Restated because every milestone below is shaped by them. Sources: `AGENTS.md`, `README.md`, and the
architecture suite in `AetherAprs.Tests/Architecture/`.

| Constraint | Practical effect on this roadmap |
|---|---|
| Architecture tests scan the **source text** of `AetherAprs/` and `AetherAprs.Android/` | New DSL types must not name `AppDbContext`, `Dispatcher.UIThread`, `IForegroundService`, Avalonia types, or `ObservableCollection` in the wrong folder. `ArchitectureBaseline.Entries` stays empty; violations get fixed, never baselined. |
| `A004`/`A005` | Modems are constructed and held only by `ModemFactory` and `PortSessionManager`. The Icom session must be created through the factory, not by a ViewModel or a page. |
| `A007` | `Channel.CreateBounded` only in files that own the consumer and the drop policy. The per-port DSP ring buffer lands with its consumer (ADR-0011). |
| `A008` | Hold a keep-alive **reason**; feature code never names `IForegroundService`. Network-audio ports need a new reason (ADR-0025). |
| `A009` | Settings documents are bind-only; everything else reads the immutable snapshot. |
| `A010`–`A012` | Startup steps, `BuildServiceProvider` and static lookups live only in `Factories/` (and `DesignData.cs`). |
| `A019` | Manifest must declare foreground-service and notification permissions. Audio capture and the Icom session both need this. |
| `DependencyDirectionTests` | No Avalonia/ViewModel/`ObservableCollection` names in `Configuration/`, `Data/`, `Models/`, `Services/` (except `Services/UI/`). Mode profiles and capability records are plain data, no UI types. |
| Localization | All user-facing text via `{loc:Loc Key}` or `Strings.Get`/`Strings.Format`; every new key in `Strings.resx` **and** all seven translations with identical key sets and format arguments, or `StringsResourceTests` fails. |
| REUSE | Every new file carries an SPDX header; markdown gets `CC-BY-SA-4.0`, code gets `GPL-3.0-or-later`. `pre-commit run reuse-lint-file --all-files` is the gate. |
| One type per file | A renamed type must move with its file, because the baseline keys on the file name. |
| 0 warnings | `TreatWarningsAsErrors`; analyzer level pinned at `11.0-Recommended`. |
| Android 13 (API 33)+ | No API floor to design around; `AudioDeviceInfo`, `SetPreferredDevice`, `UsbManager` and foreground-service types are all available. |

---

## 3. Design stance

Seven principles. When a design question is not answered by an ADR, these decide it.

1. **One DSP stack, many device backends.** A soundcard, a USB interface and an IC-705 all produce
   float samples and consume float samples. They differ in where the samples come from and how the
   transmitter is keyed — not in how bits become tones. Duplicating the modem per transport is the
   failure mode this principle forbids.

2. **Modes are data, not branches.** After M1 there is no `const` baud rate anywhere in the modem.
   A mode is a profile value: baud, tone pair, deviation, scrambler, detector. M4 and M5 are then
   mostly new profile rows and new detector parameters, not new code paths.

3. **Declare, do not probe.** The app does not try to measure what an audio channel can carry. If
   the operator selects 9600 on a channel that cannot carry it, that is visible in the statistics
   and the bits fail — the app does not silently forbid it, and does not silently pretend it works.
   The one hard gate is minimum sample rate (ADR-0017, and cf. ADR-0019).

4. **Every mode is honest about its floor.** A port row says what it can do; the settings page
   offers only that. `IAprsModem` grows a capability query (ADR-0005) so the UI has a fact to render
   instead of a guess.

5. **Nothing is verified by absence of an error.** A decoder is finished when a measured error rate
   says so, on a defined channel model, with the thresholds written down before the code exists
   (section 7).

6. **Reversibility over elegance.** Transmit-side changes default off; changes to persisted data get
   a migration and a documented fallback; a mode that turns out not to work is disabled by a
   default, not removed.

7. **The radio is a port, not a mode.** The IC-705 is its own port type (ADR-0020) because it brings
   audio, keying and control together. It reuses the modem and the mode profiles rather than
   inventing a parallel path.

---

## 4. Milestones

Ordered. Each is independently shippable: the app is releasable after every milestone, and no
milestone leaves the product worse. Sizes are relative effort, not time (ADR-0030).

| # | Milestone | Size | Risk | Depends on |
|---|---|---|---|---|
| M1 | Receiver robustness | L | Medium | — |
| M2 | Soundcard mode model + per-port audio | XL | High | M1 |
| M3 | FX.25 | M | Low | M2 |
| M4 | 300 baud HF + tuning UI | L | Medium | M1, M2 |
| M5 | 9600 baud G3RUH | L | High | M2 |
| M6 | Icom control core + network transport | XL | Very high | M2 |
| M7 | Icom USB transport | L | Medium | M6 |

```mermaid
graph TD
    M1["M1 Receiver robustness<br/>DPLL, filters, AFC, capabilities"] --> M2["M2 Soundcard mode model<br/>+ per-port audio devices"]
    M2 --> M3["M3 FX.25<br/>RS FEC at HDLC boundary"]
    M1 --> M4["M4 HF 300 baud<br/>+ tuning indicator"]
    M2 --> M4
    M2 --> M5["M5 9600 G3RUH<br/>scrambled baseband FSK"]
    M2 --> M6["M6 Icom control core<br/>+ network transport"]
    M6 --> M7["M7 Icom USB transport<br/>CDC-ACM CI-V + OS audio"]
    M4 -.->|"detector reuse"| M5
    M5 -.->|"mode profile reuse"| M6
```

---

### M1 — Receiver robustness

**Goal.** Make the existing 1200-baud decoder work against a real radio, and remove every hardcoded
mode constant so that later modes are data.

**Why first.** Everything downstream inherits this. Building 300, 9600 and Icom on top of a decoder
that only round-trips its own modulator would produce four fragile features instead of one solid
one. It is also the cheapest milestone to verify, because the failure is measurable in isolation.

**Work**

1. Parameterise the DSP: a `ModemProfile` value carries baud, mark/space frequency, deviation,
   scrambler flag and detector kind. `AfskModulator` and `AfskDemodulator` take it instead of reading
   `const`s (ADR-0007). Rename the types once, in M1, while their surface is smallest.
2. Replace the fixed sample grid with symbol-timing recovery: a digital PLL that tracks the bit clock
   and samples at the eye centre (ADR-0002).
3. Add band-pass pre-filtering and a correlator that tolerates a carrier offset (ADR-0003).
4. Add coarse + fine carrier-offset estimation, expose the estimate, and apply it (ADR-0004). In M1
   this is DSP only; the UI arrives in M4.
5. Add `IAprsModem` capability reporting (ADR-0005): supported modes, sample-rate floor, whether the
   port can transmit, whether it can key a transmitter.
6. Extract the receive statistics that already half-exist in diagnostics into a per-port
   `ModemStatistics` snapshot (frames decoded, frames rejected by FCS, estimated offset, timing error,
   dropped sample blocks) so later milestones have something to assert against.

**New types.** `ModemProfile`, `ModemMode`, `ModemCapabilities`, `ModemStatistics`, `SymbolTimingLoop`,
`CarrierOffsetEstimator`, `ToneCorrelator`.

**Persisted change.** None. M1 is behaviour only; `AfskSettings` is untouched, so no migration.

**Proof.** Channel-model tests (section 7): synthesised frames from `AfskModulator`, passed through
additive noise, a carrier offset and a sample-rate error, decoded by `AfskDemodulator`. Existing
`AfskDspTests` and `AfskModemTests` are rewritten around the profile; `HdlcFramerTests` and
`TxTimingTests` are untouched and must stay green.

**Acceptance criteria**

- 1200 baud decodes ≥ 95% of 200-frame bursts at 10 dB SNR in a 3 kHz noise bandwidth, with a
  carrier offset uniformly drawn from ±40 Hz and a sample-rate error of ±0.5%.
- 1200 baud decodes ≥ 80% of the same bursts at 6 dB SNR, same impairments.
- Zero false frames: no frame with a valid FCS is emitted that was not transmitted, across 10,000
  bursts of noise alone.
- The estimated carrier offset is reported with ≤ 5 Hz RMS error against a known injected offset.
- No `const` baud rate, tone frequency or samples-per-bit remains in the modem (enforced by a test
  that greps the production source — the same technique the architecture suite already uses).

**Risk.** A DPLL is easy to get subtly wrong: it can lock, appear to work on clean signals and fail
below a threshold. Mitigation: the noise sweep is a test parameter, not an afterthought, and the
thresholds above are asserted, not eyeballed.

**Falsification.** If, after the DPLL and AFC work, 1200 baud cannot reach the acceptance criteria on
the synthetic channel, the per-bit correlator itself is the wrong detector for Bell 202's modulation
index (h ≈ 0.83, non-orthogonal). The fallback is a frequency discriminator shared with the HF
detector (ADR-0015), which is why that ADR exists before M4. If even that fails, the conclusion is
that a from-scratch soft modem cannot meet the bar and the product answer becomes "soundcard ports
require an external TNC", which would be a major repositioning and must be raised explicitly rather
than absorbed silently.

**Docs.** `README.md` port table: the AFSK row gains "adaptive timing and carrier recovery". No
feature is promised that the app does not do.

---

### M2 — Soundcard mode model and per-port audio

**Goal.** Turn "the phone's microphone" into "a selectable audio device owned by this port", and turn
`AfskSettings` into a mode-carrying `SoundcardSettings`. This is the milestone that unblocks
everything else, including the Icom work.

**Why second.** M3, M4, M5 and M6 all need a per-port device and a mode profile. Doing it after any
of them means doing it twice.

**Work**

1. Rename `AfskSettings` → `SoundcardSettings` in place, add `Mode` and `TuneOffsetHz`, migrate
   existing rows to `Bell202_1200` so no user sees a behaviour change (ADR-0006). New EF migration;
   mapper accepts both the old and new discriminator; unknown values fall back with a warning in the
   existing `ReportUnusable` style.
2. Introduce the mode profile and its persisted shape (ADR-0007).
3. Replace the three process-wide singletons with per-port sessions created from a device selection
   (ADR-0008): an audio device catalog, a capture/playback session pair, and a lease registry.
4. Make device selection exclusive per device (ADR-0009) and enumerate devices through
   `AudioDeviceInfo` rather than a bespoke USB audio stack (ADR-0010).
5. Move demodulation off the capture callback onto a per-port worker with a bounded ring buffer and a
   counted drop policy (ADR-0011).
6. Widen PTT from a global service to a per-port keyer with declared capabilities (ADR-0012).
7. Port settings UI: device pickers (input, output), mode dropdown gated by capability, and the
   existing TX timing fields unchanged.

**New types.** `SoundcardSettings` (replacing `AfskSettings`), `SoundcardMode`, `ModemProfile`,
`AudioDeviceSelection`, `AudioDeviceDescriptor`, `IAudioDeviceCatalog`, `IAudioSessionFactory`,
`IAudioCaptureSession`, `IAudioPlaybackSession`, `IAudioDeviceLease`, `IAudioDeviceRegistry`,
`IAudioDeviceLeaseRegistry`, `ModemDspWorker`, `SampleRing`, `IPttKeyer`, `PttCapabilities`.

**Persisted change.** EF migration on the port settings row: two new columns (`Mode`,
`TuneOffsetHz`), the entity renamed, discriminator `"afsk"` still read as `SoundcardSettings`.
`SettingsSchema.CurrentVersion` is **not** involved — port settings live in the port database, not
in `settings.json`.

**Proof.** Unit tests for the lease registry (two ports, one device → second open fails with a
specific error); for the ring buffer (overflow drops the oldest block and increments a counter that
appears in `ModemStatistics`); for the mapper (old row without `Mode` loads as `Bell202_1200`; a
garbage `Mode` loads as `Bell202_1200` with a warning). Compile-time proof that no production file
constructs an `AfskModem` outside `ModemFactory` (architecture test `A004`/`A005` already covers
this).

**Acceptance criteria**

- Two ports configured with the same input device: the second start fails with a user-facing,
  localized message naming the device and the port holding it.
- Two ports on different devices run simultaneously, decode independently, and neither stalls the
  other's audio.
- A port whose mode is `G3Ruh_9600` cannot be saved on a device reporting below 44100 Hz (ADR-0019),
  and the settings UI explains why instead of silently reverting.
- Existing users' ports open with identical behaviour to M1: same mode, same timing fields, no
  reconfiguration required.

**Risk.** This is the widest blast radius in the roadmap: it touches the composition root, the
Android platform layer, `ModemFactory`, `PortSessionManager` and most AFSK tests. Mitigation: land it
in reviewable slices — catalog and lease first (inert), then sessions, then the factory switch, then
the rename — with green builds between them.

**Falsification.** If Android's device binding (`SetPreferredDevice`) proves unreliable on the target
device — for example, silently falling back to the built-in microphone while reporting the requested
device — then per-port device selection is a lie and must be replaced by an explicit "the OS routes
audio; we can only select within what it exposes" warning. The check is part of acceptance: the
running session must report the device it actually bound to, not the one requested.

**Docs.** `README.md` ports table: the AFSK row becomes "soundcard" and names modes. Requirements
section gains a note that a USB audio interface is how you get a wideband path.

---

### M3 — FX.25

**Goal.** Decode FX.25 frames transparently on receive; transmit FX.25 on soundcard ports when the
operator opts in.

**Why third.** Structurally the cheapest real win. `HdlcDeframer` is baud-agnostic and already
returns the AX.25 payload at a clean boundary, so FX.25 is a wrapper above HDLC and below the parser.
It also improves the value of M1 immediately: forward error correction reduces the frame error rate
on exactly the marginal channels M1 is tuned for.

**Work**

1. Correlation tag: a 64-bit tag preceding a Reed–Solomon block, detected at the AX.25 boundary
   (ADR-0013). Receive is always on — a soundcard port tries plain AX.25 first and falls back to
   FX.25, so no setting exists for something that can only help.
2. Reed–Solomon decode for the standard block sizes used by FX.25, correcting up to the parity
   limit, with corrected-error counts surfaced in `ModemStatistics`.
3. Transmit: opt-in per port, off by default (ADR-0014). When on, wrap the frame with the correlation
   tag and RS parity; when off, transmit plain AX.25 as today.
4. Explicitly exclude KISS ports from FX.25 (ADR-0014). A KISS TNC owns framing; wrapping frames in
   the app would produce unreadable packets. This is documented, not worked around.

**New types.** `Fx25CorrelationTag`, `Fx25Encoder`, `Fx25Decoder`, `ReedSolomonCodec`,
`Fx25Settings` (a nested value on `SoundcardSettings`, not a port type).

**Persisted change.** One nullable column on the soundcard settings row for the transmit preference.

**Proof.** Golden vectors: a known AX.25 frame, its known FX.25 encoding, and the RS parity block
computed independently; round-trip; correction of up to ⌊parity/2⌋ byte errors at known positions;
rejection beyond the limit; a frame with an unknown correlation tag is passed through as plain
AX.25 rather than swallowed.

**Acceptance criteria**

- A frame corrupted with ⌊parity/2⌋ random byte errors decodes correctly; with ⌊parity/2⌋+1 it is
  rejected, never silently accepted with a bad FCS.
- Bit-identical round trip: a plain AX.25 frame encoded as FX.25 and decoded returns the original
  payload bytes.
- With transmit off (the default), the emitted bit stream is byte-identical to M2's for the same
  packet — verified by comparing modulator input.
- No FX.25 path is reachable for a KISS port, enforced by a test on `ModemFactory`.

**Risk.** Low technical risk; the main risk is scope creep into adaptive FEC, which is explicitly
out of scope for M3.

**Falsification.** If measured frame-error improvement on the M1 channel model is under ~2 dB
equivalent at 1200 baud, FX.25 is not worth the transmit complexity; the receive path stays
(interoperability is free) and transmit is dropped from the shipped product.

**Docs.** `README.md` feature list gains "FX.25 forward error correction on receive, optional on
transmit (soundcard ports)".

---

### M4 — 300 baud HF and the tuning indicator

**Goal.** A working HF path: 300 baud, 1600/1800 Hz, operator-adjustable tuning, with a tuning
indicator good enough to align a receiver by ear and by eye.

**Why fourth.** HF is where APRS on a phone actually matters — long-range, low power, no
infrastructure. It is also the milestone that forces the AFC work to be usable rather than merely
present.

**Work**

1. HF mode profile: 300 baud, mark 1600 Hz, space 1800 Hz, 200 Hz shift (ADR-0015).
2. The HF detector: Bell 202 and HF 300 are both non-orthogonal FSK. At 300 baud with a 200 Hz shift
   the modulation index is ≈ 0.67 and one bit of integration cannot separate the tones — the
   detector is a frequency discriminator with multi-bit integration and DPLL timing, not a per-bit
   DFT (ADR-0015).
3. Operator tuning offset: a shared `TuneOffsetHz` on the mode profile that shifts both tones, applied
   on RX and TX, so an operator can dodge QRM (ADR-0004, ADR-0015).
4. Tuning UI: numeric offset readout and a two-axis mark/space indicator on the port screen
   (ADR-0016). Deliberately not a waterfall.
5. TX on HF: the same PTT and timing path, with 300 baud's longer TX delay default because HF
   transceivers and their ALC need longer to settle.

**New types.** `TuningIndicator` view component + view model, `TuneOffsetHz` on the profile,
`DiscriminatorDetector`.

**Persisted change.** None beyond `TuneOffsetHz` already added in M2.

**Proof.** HF-specific channel tests with larger frequency error (±100 Hz is normal on HF), fading
simulation (a simple two-tap time-varying model), and the AFC tracking test: a slowly drifting
carrier must be followed with the offset readout tracking it within 10 Hz.

**Acceptance criteria**

- 300 baud decodes ≥ 90% of 100-frame bursts at 10 dB SNR with ±60 Hz offset and slow drift.
- The tuning indicator resolves mark versus space unambiguously at the decode threshold, and its
  numeric offset matches the injected offset within 10 Hz.
- Transmit and receive use the same tone pair and offset: a locally transmitted frame decoded by the
  same port with a 0 Hz offset returns bit-identical payload.
- No 1200-baud regression: M1's acceptance tests still pass with M4's detector in place for the
  Bell 202 profile.

**Risk.** HF channel conditions are far more variable than anything the synthetic model captures.
The honest position: M4 proves the detector works on a defined channel model, not that it works on
40 m at night. Real off-air improvement is deferred (ADR-0029), and the roadmap says so.

**Falsification.** If the discriminator cannot meet the HF acceptance criteria but the correlator
can, the frequency discriminator is reverted for HF and the mode ships on the correlator with a
narrower offset tolerance, documented in the UI. If neither works, HF 300 is withdrawn from the
feature list rather than shipped as "experimental", because a mode that does not decode is worse
than an absent mode.

**Docs.** `README.md` ports table gains an HF row; feature list names 300 baud; the requirements
section notes HF needs an SSB transceiver and a means to get its audio in and out.

---

### M5 — 9600 baud G3RUH

**Goal.** A real 9600-baud software modem: scrambled baseband FSK, no AFSK, working wherever the
audio path is wide enough.

**Why fifth.** It needs M1's timing recovery and M2's per-port audio, and it is the mode most likely
to be limited by hardware rather than software — so it goes after the modes that are certain to work.

**Work**

1. G3RUH profile: 9600 baud, baseband FSK with ±4800 Hz deviation, self-synchronising scrambler
   (`x^17 + x^12 + 1`) applied before NRZI and removed after (ADR-0018). Scrambler and descrambler
   are their own types, testable in isolation against known sequences.
2. A different modulator path: G3RUH is not AFSK. There is no mark/space tone pair; there is a
   baseband waveform. The modulator gains a baseband mode, and the demodulator gains a matched
   filter plus discriminator/slicer path.
3. Sample-rate floor of 44100 Hz for this mode, enforced with a clear message (ADR-0019).
4. Honest UI: the mode is offered on any device reporting ≥ 44100 Hz, with a localized note that the
   audio path — phone speaker/microphone, headset, or network audio — determines whether it can
   actually carry the signal. No capability probing of the channel.
5. Statistics that make a failed attempt diagnosable: estimated bit error indication, sample
   underruns, and the actual negotiated sample rate and channel count.

**New types.** `G3RuhScrambler`, `BasebandFskModulator`, `BasebandFskDemodulator`, `Slicer`.

**Persisted change.** None.

**Proof.** Loopback through the channel model with wideband assumptions; scrambler self-synchronisation
test (any 17-bit shift of the descrambler state converges within one frame); BER measured against
injected SNR; a documented "capture and measure" procedure for the first real 9600 test.

**Acceptance criteria**

- Loopback (modulator → channel → demodulator) at 44100 Hz and 48000 Hz decodes ≥ 95% of frames at
  15 dB SNR with no offset.
- Scrambler/descrambler round-trip is bit-exact for 10 MB of pseudo-random data, including starting
  from an arbitrary mid-stream offset.
- The mode is refused below 44100 Hz with a localized message naming the required rate and the rate
  the device reported.
- Through a 300–3000 Hz band-limited channel (simulating a voice path, which is what a phone
  speaker/microphone and — probably — network audio are), the decoder fails visibly: frame error rate
  above 90%, reported in statistics, no false frames. This is a test, not a warning label.

**Risk.** High, and not primarily a software risk: most audio paths in front of this mode are
voice-band. The roadmap's position (ADR-0019) is that the app implements the mode honestly and lets
the physics decide, with diagnosable statistics.

**Falsification.** If loopback at 44100 Hz cannot meet acceptance, the sample-rate floor is wrong or
the implementation is wrong — that is a bug, not a scope question, and the milestone does not ship
until it is resolved. If loopback passes but no real hardware path produces usable decoding, the mode
remains but is relabelled in the UI as requiring a wideband interface, and `README.md` stops implying
that a phone alone can do 9600.

**Docs.** `README.md` ports table gains a 9600 row with the wideband caveat spelled out, not buried.

---

### M6 — Icom control core and network transport

**Goal.** An IC-705 (and, by descriptor, later Icom radios) as a first-class port: audio, PTT and
CAT from one session, over the radio's own network protocol, wherever the phone can reach it.

**Why sixth (and not earlier).** It depends on M2's per-port audio and mode profiles for its audio
path, and it is the largest and highest-risk milestone in the roadmap. Attempting it earlier would
stall the modes that are certain to work.

**Work**

1. `IcomSettings : IPortTypeSettings` as its own port type, carrying a mode profile and a polymorphic
   link settings pair (`IcomNetworkLinkSettings` now, `IcomUsbLinkSettings` in M7) — mirroring the
   existing `IKissTransportSettings` pattern (ADR-0020).
2. Control core: token handshake, session state machine, keepalive, CI-V codec, audio jitter buffer,
   per-session statistics. Model-agnostic, driven by a descriptor table with the IC-705 entry first
   (ADR-0021).
3. Token authentication as the primary path; legacy `0x80` login documented as low-priority future
   work (ADR-0022).
4. Broadcasting discovery (local-only convenience) plus manual `host:port`; one latency-tolerant transport
   for any reachable address, with no separate topology mode (ADR-0023).
5. Credentials through `ISecretProtector` — Keystore on Android — with `CredentialsUnavailable` when
   the key is lost, reusing the exact path `PortRegistry` already implements for APRS-IS (ADR-0024).
6. Network audio as an audio backend for the shared modem (ADR-0020): the Icom port's audio sessions
   present the same capture/playback contract as a soundcard, so `AfskModem` and the mode profiles
   are unchanged.
7. Foreground keep-alive with a new reason, and the manifest permissions `A019` requires (ADR-0025).
8. A mock radio for tests: a test double speaking the token handshake, CI-V echo and audio loopback
   (section 7).

**New types.** `IcomSettings`, `IcomLinkSettings` (+ `IcomNetworkLinkSettings`), `IIcomControlCore`,
`IcomModelDescriptor`, `IcomModelCatalog`, `IcomSession`, `IIcomTransport`, `IcomNetworkTransport`,
`IcomCivCodec`, `IcomTokenHandshake`, `IcomAudioJitterBuffer`, `IcomSessionStatistics`,
`IcomDiscoveryService`, `KeepAliveReason` addition.

**Persisted change.** New port type: a discriminator `"icom"`, new settings rows (link settings, mode
profile, credentials as protected strings), a new mapper branch with the same defensive treatment,
and an EF migration. No change to existing port rows.

**Proof.** Protocol tests against the mock radio: handshake success/failure, token expiry and
reconnect, keepalive timeout, CI-V request/response for frequency and mode, audio loopback through
the jitter buffer, credential loss → `CredentialsUnavailable` without failing the port list.

**Acceptance criteria**

- Connect to a mock radio over loopback UDP, key PTT, send an APRS frame, receive it back, and see
  frequency and mode reported in the UI.
- Kill the mock mid-session: the port reports a specific failure reason, retries with backoff, and
  does not spin or leak sockets (verified by a connection-count assertion).
- Credentials survive an app restart via Keystore; a simulated Keystore loss marks the port
  `CredentialsUnavailable` and leaves every other port working.
- A wrong password produces a localized error, exactly one log event, and no credential in the log —
  the log assertion is part of the test.
- 9600 over network audio is measurable through the loopback BER procedure (ADR-0026) — the result is recorded,
  whatever it is.

**Risk.** Very high. The protocol is reverse-engineered from community implementations, not a
published specification; firmware varies; audio format and framing details differ by model and by
firmware generation. The descriptor design (ADR-0021) exists to keep that variance out of the core,
and the mock radio exists so the core can be tested without the hardware in hand.

**Falsification.** If token auth turns out to be required *and* undocumented in a way that cannot be
determined from the radio in hand, the fallback is legacy login (ADR-0022 promotes it from
low-priority to required), which is a smaller change than it looks because the transport and the state
machine are shared. If audio transport works but cannot carry a decodable 1200-baud signal, the Icom
port still ships as a remote head (PTT + frequency + mode) with audio marked read-only, and the modem
integration is deferred — this must be stated in `README.md`, not discovered by users.

**Docs.** `README.md` feature list and ports table gain the Icom row; requirements section notes the
radio's network setup, that reaching it over the internet needs port forwarding or a VPN, and that the
protocol is unencrypted.

---

### M7 — Icom USB transport

**Goal.** The same Icom port, wired: CI-V over the radio's USB serial port, audio through the OS.

**Why last.** It is the same control core with a different link, so it is only worth doing after the
core is proven over the network. It also depends on M2's device enumeration for audio.

**Work**

1. `IcomUsbLinkSettings`: serial device selection and the two audio device selections, reusing
   `AudioDeviceSelection` from M2 (ADR-0027, ADR-0028).
2. USB CI-V transport: CDC-ACM for the radio's own port, plus FTDI and CP210x for third-party cables,
   speaking the same `IcomCivCodec` as the network link (ADR-0027).
3. USB permission handling and a cable test in the settings page that verifies a CI-V round trip
   before the port is saved.
4. Audio for the USB link is an ordinary per-port device selection — no custom USB audio stack
   (ADR-0028).

**New types.** `IcomUsbLinkSettings`, `IcomUsbTransport`, `CdcAcmSerialDevice`, `FtdiSerialDevice`,
`Cp210xSerialDevice`, `IUsbSerialDeviceCatalog`.

**Persisted change.** Second link derivation on `IcomLinkSettings`; mapper branch; EF migration for
the new rows.

**Proof.** Serial device tests against a simulated serial endpoint (framing, escape sequences,
timeouts, partial reads); CI-V codec tests are shared with M6 and must not be duplicated; permission
denial path.

**Acceptance criteria**

- A CI-V round trip over a simulated CDC-ACM endpoint returns frequency and mode within 2 s.
- A cable test distinguishes "no device", "permission denied", "not a CI-V radio" and "wrong baud
  rate" with four distinct localized messages.
- Switching an existing Icom port from the network link to USB keeps its mode profile and TX timing intact.
- No production file other than the link construction names a serial class (architecture test in the
  style of `A004`).

**Risk.** Medium. Android USB serial is well-trodden but permission and detach handling is fiddly;
third-party cable chips add drivers that must not leak into the core.

**Falsification.** If CDC-ACM works but third-party chips prove unreliable, ship CDC-ACM only and
document that third-party adapters are unsupported — a one-line scope reduction, not a design change.

**Docs.** `README.md` ports table: Icom row gains "network or USB".

---

## 5. Cross-cutting concerns

### 5.1 Persistence and migration policy

| Change | Requires |
|---|---|
| New field on an existing port type | Column + EF migration + mapper defensive read |
| New port type | Discriminator on `IPortTypeSettings` + rows + mapper branch + migration |
| Renamed type or property | Migration *and* old value still read (ADR-0006) |
| New `settings.json` value | Binding document + immutable snapshot + compiled default |
| Renamed `settings.json` property | `SettingsSchema.CurrentVersion` bump + `ISettingsMigration` |

Port settings and `settings.json` are different systems. This roadmap touches the port database four
times (M2, M3, M6, M7) and `settings.json` not at all. Do not conflate them.

### 5.2 Capability model

After M1 every port can answer three questions: which modes it supports, what its minimum sample rate
is, and what keying it can do. The UI renders facts. Adding a mode means adding a profile and a
capability entry, never an `if` in a view model.

### 5.3 Localization

Each milestone adds keys. Seven translations plus English, identical key sets, identical format
arguments, or the build fails. Plan for the translation pass inside each milestone, not at the end.
`locales_config.xml` only changes if a new language is added — none is planned.

### 5.4 Logging and privacy

Structured `ILogger<T>` only. Never log credentials, message text, raw audio frames or exact
positions. The Icom work adds a temptation to log protocol frames — the rule is that frame *types* and
*lengths* may be logged, contents may not, and the token handshake logs only success or failure.

### 5.5 Battery, thermals and keep-alive

A 44100 Hz capture loop with a per-port DSP worker and a network audio session is a foreground
activity. Each running port holds a keep-alive **reason** (never `IForegroundService` by name,
`A008`). M2 adds a reason for capture, M6 for a network session. The manifest declares the
foreground-service and notification permissions (`A019`).

### 5.6 Diagnostics

`ModemStatistics` is the single place a user or a maintainer looks when something does not decode:
frames decoded, FCS rejections, corrected FX.25 errors, estimated carrier offset, timing error,
dropped sample blocks, negotiated sample rate, and for Icom sessions, round-trip latency and
keepalive state. It is surfaced in the port detail page and included in diagnostics exports.

---

## 6. Out of scope

Deliberately excluded, with the reason, so nobody assumes they are implied.

| Excluded | Why |
|---|---|
| AX.25 connected mode (real sessions, retransmission, windowing) | UI frames are all APRS needs. Adding connected mode is a second protocol stack and a different product. |
| APRS-IS gating / igate improvements | Orthogonal to the modem and Icom work; would dilute all seven milestones. |
| Icom models beyond descriptors | The core is model-agnostic (ADR-0021); supporting a radio means writing a descriptor row and testing it, not new architecture. |
| Icom Bluetooth audio | The IC-705 does not do audio over Bluetooth; audio is over the network and USB. Bluetooth remote control is not planned. |
| Legacy Icom `0x80` login | Token auth is primary; legacy is documented as low-priority future work (ADR-0022). |
| Custom USB audio stack (isochronous transfers) | Not supportable through public Android APIs; device selection goes through `AudioDeviceInfo` (ADR-0010, ADR-0028). |
| Real off-air capture corpus in the repository | Synthetic vectors only for now; the upgrade path is recorded as low priority (ADR-0029). |
| Adaptive FX.25 FEC strength | Not worth the complexity until per-port error statistics exist at scale. |
| Waterfall / spectrum view | The tuning indicator is deliberate scope (ADR-0016); a spectrum view belongs with the Icom scope stream, which is not in this roadmap. |
| RTTY, PSK31, other modes | The architecture will allow them; the roadmap does not promise them. |

---

## 7. Verification strategy

**Channel model, not just loopback.** Every decoder is tested against a defined impairment set:
additive white Gaussian noise at a stated SNR in a stated bandwidth, carrier offset, sample-rate error,
optional fading, optional band-limiting. The thresholds in each milestone's acceptance criteria are
the contract.

**Golden vectors, committed.** Synthesized modulator output for known bit patterns, HDLC framing
vectors, CRC vectors, FX.25 parity vectors and scrambler sequences. Deterministic, small, no licensing
questions. Real captures are deferred (ADR-0029) with a documented procedure for adding them later.

**Mock radio.** A test double speaking the Icom token handshake, CI-V echo and audio loopback over
loopback UDP, so M6 is testable with no hardware and in CI.

**Source-text tests.** Where a rule is architectural rather than behavioural — no `const` baud rate,
no serial class outside the link, no modem construction outside the factory — the test greps the
production source, exactly as the existing architecture suite does. That suite is the precedent and
the tool.

**What a green build does not prove.** `VersionScriptTests` and `SbomTests` self-skip without `bash`
and `python3`. A green local run is not proof that release scripts ran. Say so when reporting.

---

## 8. ADR index

| ADR | Title | Milestone |
|---|---|---|
| [0001](adr/0001-adopt-madr-format.md) | Adopt MADR-format ADRs in `docs/adr/` | — |
| [0002](adr/0002-symbol-timing-recovery-with-dpll.md) | Symbol timing recovery with a digital PLL | M1 |
| [0003](adr/0003-band-pass-filtering-and-correlator.md) | Band-pass pre-filtering and correlator design | M1 |
| [0004](adr/0004-carrier-offset-estimation.md) | Carrier offset estimation and correction | M1, M4 |
| [0005](adr/0005-modem-capability-query.md) | Capability query on `IAprsModem` | M1 |
| [0006](adr/0006-rename-afsk-settings-to-soundcard-settings.md) | Rename `AfskSettings` to `SoundcardSettings` | M2 |
| [0007](adr/0007-mode-profile-as-data.md) | Mode profile as data, one soundcard port type | M1, M2 |
| [0008](adr/0008-per-port-audio-sessions.md) | Per-port audio sessions replace global singletons | M2 |
| [0009](adr/0009-exclusive-audio-device-lease.md) | Exclusive lease per audio device | M2 |
| [0010](adr/0010-audio-device-enumeration.md) | Audio device enumeration through `AudioDeviceInfo` | M2 |
| [0011](adr/0011-per-port-dsp-worker.md) | Per-port DSP worker with a bounded sample ring | M2 |
| [0012](adr/0012-per-port-ptt-keyer.md) | Per-port PTT keyer replaces the global PTT service | M2 |
| [0013](adr/0013-fx25-receive-at-hdlc-boundary.md) | FX.25 receive always on, at the HDLC/AX.25 boundary | M3 |
| [0014](adr/0014-fx25-transmit-opt-in.md) | FX.25 transmit opt-in; KISS excluded | M3 |
| [0015](adr/0015-hf300-discriminator-detector.md) | HF 300 profile and discriminator detector | M4 |
| [0016](adr/0016-tuning-indicator-ui.md) | Numeric offset and two-axis tuning indicator | M4 |
| [0017](adr/0017-minimum-sample-rate-per-mode.md) | Minimum sample rate per mode | M2, M5 |
| [0018](adr/0018-g3ruh-9600-baseband-fsk.md) | 9600 G3RUH as scrambled baseband FSK | M5 |
| [0019](adr/0019-declare-do-not-probe.md) | Declare, do not probe: no channel capability detection | M5 |
| [0020](adr/0020-icom-network-as-port-type.md) | Icom network link as its own port type reusing the modem | M6 |
| [0021](adr/0021-icom-control-core-descriptors.md) | Icom control core with per-model descriptors | M6 |
| [0022](adr/0022-icom-token-authentication.md) | Icom token authentication first, legacy login deferred | M6 |
| [0023](adr/0023-icom-network-discovery-and-topology.md) | Network discovery; one latency-tolerant transport for LAN and WAN | M6 |
| [0024](adr/0024-icom-credential-storage.md) | Icom credentials through `ISecretProtector` | M6 |
| [0025](adr/0025-network-audio-keepalive.md) | Foreground keep-alive reason for network audio ports | M6 |
| [0026](adr/0026-9600-over-network-unverified.md) | 9600 over Icom network audio is unverified until measured | M6 |
| [0027](adr/0027-icom-usb-civ-transport.md) | USB CI-V transport sharing the CI-V codec | M7 |
| [0028](adr/0028-usb-audio-via-os-devices.md) | USB audio only through OS device selection | M7 |
| [0029](adr/0029-synthetic-verification-corpus.md) | Synthetic golden vectors now, off-air corpus later | All |
| [0030](adr/0030-size-classes-not-dates.md) | Size classes and falsification, not dates | — |

---

## 9. Risk register

| Risk | Where | Severity | Mitigation | Trigger to act |
|---|---|---|---|---|
| DPLL cannot meet the 1200 acceptance bar | M1 | High | Fallback to discriminator detector (ADR-0015) | M1 acceptance fails |
| Android device binding silently falls back to the built-in mic | M2 | High | Report the actually-bound device; acceptance test | Reported device ≠ requested |
| Per-port audio refactor destabilises port sessions | M2 | Medium | Land in four inert-to-live slices, green between each | Any session regression in `AetherAprs.Tests` |
| 9600 cannot work through available audio paths | M5 | High | Honest UI, wideband interface requirement, diagnosable stats | Loopback passes, hardware fails |
| Icom protocol details differ by firmware | M6 | Very high | Descriptor table, mock radio, measured-from-hardware notebook | Any field that cannot be confirmed on the radio |
| Icom network audio cannot carry APRS audio | M6 | High | Measure with the 9600/1200 loopback procedure (ADR-0026) | Measured frame error rate unusable |
| Token handshake undocumented in part | M6 | High | Legacy login as the fallback (ADR-0022) | Handshake cannot be completed |
| Scope creep into AX.25/igate/scope work | All | Medium | Section 6 is explicit and cited in review | Any PR adding those types |
| Localization drift | All | Low | `StringsResourceTests` blocks it | Build failure |

---

## 10. Definition of done, per milestone

A milestone is done when all of these are true, not when the code compiles.

1. Acceptance criteria passed, with the numbers recorded in the milestone's ADR or a note beside it.
2. `dotnet build AetherAprs.slnx` with zero warnings.
3. Full `AetherAprs.Tests` suite green, including the architecture suite with an empty baseline.
4. Every new file has valid REUSE metadata; `pre-commit run reuse-lint-file --all-files` passes.
5. Every new user-facing string is in all eight resource files with matching arguments.
6. `README.md` updated for the shipped behaviour — port table, feature list and requirements as
   applicable. Docs that overstate are worse than docs that lag.
7. Falsification note reviewed: does the evidence still support continuing to the next milestone?