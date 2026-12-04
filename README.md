<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# AetherAprs

![AetherAprs](Logo/Logo.svg)

**A complete APRS station in your pocket.** AetherAprs is an Android APRS client that
does the thing handheld apps usually skip: it transmits. APRS-IS over the internet, KISS
over TCP, Bluetooth Classic or Bluetooth LE, and a real 1200-baud AFSK soundcard modem
that keys your radio — all in one app, with the packet history, maps, messaging and
offline capability to make it useful when you are actually out in the field.

No account, no cloud, no subscription. Your station identity, your passcode, your
history and your position stay on the device, in an app-private database protected by
the Android Keystore.

---

## Why this app

Most APRS apps are either a viewer (APRS-IS only, receive-only) or a single-purpose
utility (a KISS terminal, a tracker, a chat client). AetherAprs treats the phone as a
full station:

- **Every transport in one place.** Internet, TCP TNC, Bluetooth TNC, BLE TNC and a
  software AFSK modem can run *at the same time* as independent ports, each with its own
  receive/transmit, map-visibility and digipeat permission.
- **It beacons intelligently.** Instead of a fixed timer that wastes the channel when you
  are parked and misses your position when you are moving, dynamic beaconing picks the
  interval from your speed and reacts to course changes — with Walk, Drive and Custom
  presets you can tune.
- **History you can search.** Every packet is stored in SQLite with retention you
  control, and the packet list, the map, station search and the details view all read the
  same indexed store, so a station you heard two days ago is one search away.
- **Maps that work offline.** Download an area as MBTiles before you leave coverage, or
  point the app at your own `.mbtiles` file. Tile cache lives inside the database — no
  stray image files, no orphaned cache directory.
- **Privacy as a default, not a setting.** Message text is hidden in notifications unless
  you opt in, Android backup is disabled, credentials live in the Keystore, and the
  support report is redacted before it ever leaves the app.
- **Honest engineering.** A validated dependency-injection graph, an ordered startup
  sequence with per-step failure reporting, pre-migration database backups, atomic
  settings writes, and an architecture rule suite that fails the build when a boundary
  is crossed.
- **A receiver that is measured, not assumed.** The AFSK demodulator recovers the symbol
  clock and the carrier offset by itself, and the numbers are asserted as tests rather
  than described: on a synthetic channel with 3 kHz of noise, ±40 Hz of carrier offset
  and ±0.5 % of sample-clock error it decodes at least 95 % of frames at 10 dB SNR and
  at least 80 % at 8 dB, and reports the carrier offset to within 5 Hz RMS. Ten thousand
  bursts of noise alone produced no frame with a valid checksum.
- **300 baud HF mode with a numeric tuning indicator.** The 30 m HF APRS mode runs at 300
  baud on 1600/1800 Hz. Because HF operators sit off frequency, the port carries a manual
  tuning offset that moves both tones on receive and transmit, and a tuning indicator shows
  the measured carrier offset as a signed number plus a two-axis mark/space crosshair.
  Measured on the same synthetic channel at 10 dB SNR within a ±40 Hz window it decodes
  98 % of frames plain and 93 % through a two-tap fading model, reporting the offset to
  within 1.2 Hz. This is a defined channel model, not off-air performance.
- **9600 baud G3RUH with an honest failure mode.** The 9600 mode is real scrambled baseband
  FSK, not AFSK: the G3RUH scrambler, a matched filter, a phase-only timing loop and an
  adaptive slicer, all independently tested. Loopback at 44.1 kHz and 48 kHz decodes 100 % of
  200-frame bursts at 15 dB on the defined channel. It needs a wideband audio path — a USB or
  line interface — and a 300–3000 Hz voice path fails visibly (over 90 % frame errors, a low
  symbol-confidence statistic), never silently.

AetherAprs is built on Avalonia 12 and .NET 11: the UI is XAML/MVVM, the data layer is EF
Core over SQLite, and the packet stack (AX.25, KISS, APRS parsing/serialization, AFSK
modulation and demodulation) is written in C# with no native DSP dependency.

---

## What it does

### Ports — connect however you can

A *port* is one route to the APRS network. Configure as many as you like; they run
independently and can be enabled, disabled and reconnected separately.

| Port type | Use it for | Notable options |
|---|---|---|
| **APRS-IS** | Internet connectivity, worldwide traffic | Server, port, passcode, server-side filter; defaults to `rotate.aprs2.net:14580` with filter `m/50`; passcode `-1` for read-only |
| **KISS over TCP** | Direwolf, a TNC on your LAN, a Raspberry Pi gateway | Host and port (default `127.0.0.1:8001`) |
| **KISS over Bluetooth Classic (SPP)** | Serial-style Bluetooth TNCs and radios | Device address and remembered name |
| **KISS over Bluetooth LE (GATT)** | BLE TNCs and trackers | Service/RX/TX characteristic UUIDs; defaults to the Nordic UART Service, with built-in UUIDs for LoRa APRS trackers |
| **Soundcard** | No TNC at all — just a phone, a cable and a radio | Bell 202 1200 baud (1200/2200 Hz), 300 baud HF (1600/1800 Hz) and G3RUH 9600 baud baseband software modems with adaptive symbol timing, carrier recovery and offset estimation, per-port audio device selection, PTT via VOX or speaker-mic routing, TX delay, TX tail, slottime and p-persistence; a manual tuning offset that moves both tones on receive and transmit, and a numeric + two-axis tuning indicator on HF; decodes **FX.25** forward-error-corrected frames transparently on receive. **9600 needs a wideband audio path** — see below |

Per-port controls: **receive**, **transmit**, **show on map** (history is kept while
hidden and comes back when re-enabled) and **allow digipeat**.

**FX.25 forward error correction on receive** (always on; transparent). Transmit did not
meet the SNR requirements and is not shipped. FX.25 is not supported on KISS ports
(Bluetooth, TCP, BLE) because KISS TNCs own framing; wrapping frames in the app would
produce unreadable packets.

Connection state is supervised, not fire-and-forget: reconnects are bounded and
observable, a failed port reports why, and a stored credential that the platform secret
store cannot return is flagged on *that* port so the rest of your configuration still
loads.

### Dynamic beaconing that fits how you are moving

Position reports are transmitted on a schedule derived from your actual speed:

- **Walk preset** — slow 30 min, normal 10 min, fast 5 min; fast above 15 km/h, slow
  below 2 km/h; 100 m minimum movement; a 15° course change triggers a report.
- **Drive preset** — slow 10 min, normal 2 min, fast 30 s; fast above 60 km/h, slow below
  10 km/h; 500 m minimum movement.
- **Custom preset** — every interval, threshold, course-change angle, minimum distance
  and comment is yours.

The settings are validated as a set (for example, a configuration that would report
faster movement *less* often is refused, with an explanation). You can also send a manual
beacon at any moment and see the beacon status on the home page, so a suppressed or
failed transmission is something you can see rather than guess at.

Position reports can be encoded **uncompressed** (readable on the air and in any client),
**compressed**, or **Mic-E** (latitude packed into the AX.25 destination, the most compact
form). The default is uncompressed: the safer choice for a new install.

### Digipeating and gating

- **Digipeater**: opt in, then decide which aliases you answer — `WIDE1-1` fill-in,
  `WIDE2-N` wide, `TRACEn-N` trace — whether your callsign is inserted into the path, and
  which ports may be digipeated. A bounded decision log and history keep a repeated packet
  from looping the network.
- **APRS-IS → RF gate**: off by default, with a callsign allowlist (entries without an
  SSID cover every SSID of that base) so you decide exactly whose traffic reaches your
  transmitter.
- **RF → APRS-IS gate**: off by default as well. Nothing leaves your station in either
  direction until you deliberately turn it on.

### Messaging, objects and bulletins

- APRS messages with **ACK/REJ** handling, automatic acknowledgement, configurable retry
  count, retry timeout and message expiry. Delivery state is owned by a durable outbox, so
  a message survives a restart and is retried rather than silently lost.
- **Conversations** grouped per peer, notification deep links that open the right
  conversation when you tap, and notification suppression for the thread you already have
  open.
- **Message templates** with named fields and defaults (`{summit} {freq} {mode}
  {comment}` style), so a SOTA spot or a routine check-in is two taps instead of typing
  on a phone keyboard in the rain.
- **Objects and items** you create, move and kill; **bulletins** you send and read.
- Full packet coverage: position, weather, telemetry, status, query, capabilities,
  third-party, raw GPS, unknown-frame retention. Nothing is dropped just because the app
  does not have a special screen for it.

### Maps that survive losing signal

- Mapsui + BruTile with OpenStreetMap online tiles, cached persistently in the
  application database.
- **Offline region download**: draw or enter a bounding box, pick a zoom range, and the
  app fetches and packages the area as MBTiles — with a free-space check before it starts
  and `.partial` files so an interrupted download never looks complete.
- **Bring your own `.mbtiles`** file for a region you already prepared; a corrupt package
  is reported as such instead of rendering a blank map.
- Received beacons and your own position are separate layers, with grid-based marker
  clustering so a busy channel stays readable, and a shared filter service so the packet
  list and the map always agree about which packets and which ports are visible.

### Packet history you control

- Every received and transmitted packet is stored in SQLite.
- **Retention**: 30 days and 100,000 rows by default, both configurable; undelivered
  outbound messages are exempt from trimming until they reach a terminal state.
- **Paged queries** with an index-backed cursor, so scrolling a huge history does not
  load it all, plus station/object search across stored traffic.
- **Display window**: last hour, day, week, month, everything, or a custom hour count;
  history can also be off at startup if you want a clean map.

### Diagnostics that respect the operator

- A **redacted support report** as JSON: configuration shape, port state, lifecycle
  telemetry and recent diagnostic events — with credentials, message text, raw frames and
  exact positions removed.
- Structured logging through `ILogger` (logcat on Android), a bounded in-memory event
  store, and Android lifecycle telemetry (process start, activity create/resume/pause,
  permission results, foreground rejections) so a field problem can be reconstructed.

---

## Privacy and security

| Concern | How AetherAprs handles it |
|---|---|
| APRS-IS passcodes | Stored through an Android Keystore-backed secret protector; a credential that cannot be restored is reported per port, and the port cannot transmit until you re-enter it |
| Database contents | Kept in the app-private data directory, never in shared storage |
| Backups | `android:allowBackup="false"`; explicit data-extraction rules |
| Notification previews | Message text is hidden by default |
| Support reports | Redacted before writing; you choose whether to share them |
| Bluetooth location claim | The app declares `BLUETOOTH_SCAN` with `neverForLocation` and the code is tested to never derive a position from a scan |
| Android components | Every activity, service and receiver declares its export explicitly; every `PendingIntent` is immutable; wake locks always carry a timeout |

---

## Reliability, by construction

These are not aspirations in a doc — each one has a test:

- **One composition root.** Services are registered in a single factory and the container
  is built with `ValidateOnBuild` and `ValidateScopes`, so a missing or mis-scoped
  registration fails at startup with the offending type instead of at 2 a.m. on a hill.
- **One ordered startup sequence** (database → settings → ports → permissions → location →
  maintenance → storage → consumers → sessions) with optional steps that degrade a feature
  instead of blocking the app.
- **Database upgrades that cannot eat your data.** Pending migrations are applied on
  startup after the existing database is copied to a `.pre-migration.bak` file; a failure
  raises an exception that names the preserved copy.
- **Settings that cannot eat your data either.** The settings file carries a schema
  version and is upgraded through a migration pipeline; newer files written by a newer
  build are backed up rather than overwritten, and writes are atomic.
- **Trimming-safe by design.** The core library is marked `IsTrimmable`, so the trim
  analyzer runs on every build and a reflection hazard fails locally instead of only in a
  release publish. Release APKs are trimmed and precompiled with ReadyToRun.
- **A supervised packet path.** Inbound packets flow through one bounded ingest queue into
  the storage service; every outbound producer goes through one broadcast path that owns
  the "record versus transmit" ordering. No feature quietly writes to the database or
  keys the transmitter.

---

## Screens

Home (map, beacon status, manual beacon) · Packets · Packet details · Messages ·
Conversation · Message templates · Objects · Object details · Object editor · Bulletins ·
Search · Ports · Add/edit port · Settings · Dynamic beaconing · Offline map download ·
Support

---

## Install

Grab the signed APK from the
[releases page](https://github.com/ruilvo/AetherAprs/releases). Every release ships:

- `AetherAprs-vX.Y.Z.apk` plus its `.sha256` checksum,
- a CycloneDX **SBOM** of the exact dependency graph the APK was built from, plus its
  checksum,
- a **build-provenance attestation**.

Release tags follow `vMAJOR.MINOR.PATCH` with an optional `-alpha.N`, `-beta.N` or `-rc.N`
suffix; the Android version code is packed from the tag, so upgrades are monotonic.

Requirements: **Android 13 (API 33) or newer**. Bluetooth and Bluetooth LE are declared
optional, so the app installs and runs on devices without them — APRS-IS over the internet
needs nothing else.

**Soundcard mode audio requirements:** Soundcard mode (1200 baud Bell 202) uses the device's
built-in microphone and speaker by default and works on any phone. For wideband modes (HF,
9600 baud) or higher fidelity, connect a USB audio interface; the app selects audio devices
through the Android audio API and supports any device the platform recognizes.

**HF 300 baud requirements:** HF APRS needs an **SSB transceiver** (the 30 m band is the
common calling channel) and a way to get the phone's audio in and out of it — a USB audio
interface or a shielded audio cable to the radio's data/accessory port. Because the
operator's station can sit tens of hertz off frequency, tune within the ±40 Hz window the
mode is measured to, using the port's tuning indicator: it shows the measured carrier offset
and a crosshair that says which way to turn the dial. HF is a long-range, low-power mode with
no infrastructure; it is slower and less forgiving than a 1200 baud VHF link.

**9600 baud G3RUH needs a wideband audio path.** The 9600-baud mode is scrambled baseband
FSK, not AFSK: the audio is a full-bandwidth signal the radio's own FM stage turns into the
±4.8 kHz deviation the standard defines. It therefore needs an audio path that carries the
whole baseband — a USB audio interface or a line-level connection to the radio's data port.
A phone's built-in speaker and microphone, and most network-audio codecs, band-limit to
roughly 300–3000 Hz and **cannot carry it**: on such a path the mode fails, loudly. The
receiver's symbol-confidence statistic drops and almost every frame is lost — the app does
not pretend the mode works on a voice path, and does not silently fall back to 1200 baud.
The app refuses to save a 9600 port only when the device's sample rate is below the mode's
floor (44.1 kHz); whether the analogue path is wide enough is something only you and the
statistics can judge.

### First run

1. **Settings** → enter your callsign and SSID, choose your symbol.
2. **Ports** → add **APRS-IS** for internet traffic (or a KISS/AFSK port if you have a
   radio connected). Watch for the permission prompts on first launch — notifications,
   Bluetooth, microphone and location are requested once, and denying one only degrades
   the feature that needs it.
3. **Dynamic beaconing** → pick Walk, Drive or Custom, or leave beaconing off and send
   position reports manually from Home.
4. Optionally **download an offline map area** before you lose coverage.

---

## Languages

English (neutral), German, Spanish, French, Italian, Polish, Portuguese and Brazilian
Portuguese. All are selectable in Android's per-app language settings, and the build
fails if a translation drifts from the English key set or drops a format argument.

---

## Building from source

Prerequisites: .NET SDK **11.0.100** (pinned in `global.json`), the Android workload
(`dotnet workload install android`) and an Android SDK/JDK for the Android head.

```powershell
dotnet restore AetherAprs.slnx
dotnet build AetherAprs.slnx
dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj
```

Deploy straight to a connected device:

```powershell
dotnet build --no-restore -t:Run AetherAprs.Android/AetherAprs.Android.csproj -p:TargetFramework=net11.0-android -p:Configuration=Debug
```

Release-quality package, versioned from a git tag (this is the same script CI uses):

```bash
bash .github/scripts/build-release-apk.sh --dry-run   # show the publish command
TAG=v1.2.3 bash .github/scripts/build-release-apk.sh
```

Warnings are errors (`TreatWarningsAsErrors`), the analyzer set is pinned rather than
floating, and every new file needs REUSE-accepted SPDX headers — `reuse lint` is part of
CI. See [`AGENTS.md`](AGENTS.md) for the architecture rules and contribution workflows.

**Test suite**: 3,713 tests, including an architecture suite that scans the production
source for boundary violations (no EF access from feature code, no UI dispatch outside the
UI adapters, no modem construction outside the factory, Android export/`PendingIntent`/
wake-lock/permission rules, workflow pinning, SBOM and release-script behaviour), and the
`docs/adr/` corpus for the decision-record rules in
[ADR-0001](docs/adr/0001-adopt-madr-format.md).

Decisions are recorded as ADRs in [`docs/adr/`](docs/adr/) and sequenced by
[`docs/ROADMAP.md`](docs/ROADMAP.md), which is the plan for the modem modes, receiver
robustness and Icom integration work. Nothing in that roadmap is shipped until its
acceptance criteria are met.

---

## License

AetherAprs is free software, licensed under the **GNU General Public License v3.0 or
later**. The full text is in [`LICENSES/GPL-3.0-or-later.txt`](LICENSES/GPL-3.0-or-later.txt);
documentation is CC-BY-SA-4.0 and configuration files are CC0-1.0 as declared per file.

The APRS symbol artwork is a third-party collection with mixed provenance — some symbols
are original vector work, some are public domain, some are CC-BY-SA, and a few are
brand logos owned by their respective companies. Per-symbol details are in
[`AetherAprs/Assets/Aprs/COPYRIGHT.md`](AetherAprs/Assets/Aprs/COPYRIGHT.md); read it
before redistributing the artwork.

APRS was created by Bob Bruninga, WB4APR. AetherAprs is an independent implementation and
is not affiliated with APRS-IS operators, TNC vendors or radio manufacturers.

---

## Contributing

Bug reports and patches are welcome. Before opening a pull request, run the build and the
test suite, run `pre-commit run reuse-lint-file --all-files`, and keep the change inside
the scope you are fixing. Architectural boundaries are enforced by tests rather than
review discipline — if a rule fails, fix the code or re-scope the work; do not baseline a
new violation.
