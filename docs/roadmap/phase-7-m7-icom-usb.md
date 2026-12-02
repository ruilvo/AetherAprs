<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# Phase 7 — M7: Icom USB transport

[Back to the roadmap](../ROADMAP.md)

**Goal.** The same Icom port, wired: CI-V over the radio's USB serial port, audio through the OS.

**Why last.** It is the same control core with a different link, so it is only worth doing after the
core is proven over the network. It also depends on M2's device enumeration for audio.

**What Phase 0 makes cheaper here.** USB permission handling is not a new mechanism. `T-005`–`T-008`
reduced permissions to one gateway, one queue, one outcome type and one classifier, so the USB permission
is a member of an existing closed set plus one prompt. Landing M7 before Phase 0 would have made it a
fifth permission path.

**Risk.** Medium. Android USB serial is well-trodden but permission and detach handling is fiddly;
third-party cable chips add drivers that must not leak into the core.

---

#### T-079 — The USB link settings

| | |
|---|---|
| Size | S |
| Depends on | T-063 |
| Closes | — |
| ADR | ADR-0027, ADR-0028 |

**Files.** new `AetherAprs/Configuration/IcomUsbLinkSettings.cs`,
`AetherAprs/Configuration/IcomLinkSettings.cs`

**Do exactly this.**

1. `IcomUsbLinkSettings : IcomLinkSettings` with: the serial device selection, and the two audio device
   selections (input, output) reusing `AudioDeviceSelection` from T-028. No new audio abstraction.
2. USB audio is **not** a custom stack. It is an ordinary per-port device selection (ADR-0028); the OS
   routes it and the app selects within what the OS exposes.

**Write these tests first.** Append to `IcomLinkSettingsTests`

- `AUsbLink_RoundTripsThroughItsRecord`.
- `TheUsbLink_UsesTheSameAudioSelectionTypeAsASoundcard` — the reuse, asserted.

**Done when.** Both tests pass.

---

#### T-080 — CDC-ACM CI-V transport

| | |
|---|---|
| Size | M |
| Depends on | T-079, T-069 |
| Closes | — |
| ADR | ADR-0027 |

**Files.** new `AetherAprs.Android/Services/Transports/CdcAcmSerialDevice.cs`,
new `AetherAprs.Android/Services/Transports/IcomUsbTransport.cs`

**Do exactly this.**

1. `IcomUsbTransport : IIcomTransport` — the second real implementation, which is why `IIcomTransport`
   exists at all.
2. It speaks the same `IcomCivCodec` as the network link. Not a copy, not a fork.
3. Port configuration: baud rate from the descriptor, 8-N-1, no flow control unless the descriptor says
   otherwise.
4. Framing escape sequences, timeouts and partial reads are handled here, not in the core.

**Write these tests first.** `AetherAprs.Tests/Modems/Icom/UsbTransportTests.cs`

- `ACivRoundTripOverASimulatedEndpoint_ReturnsTheFrequencyWithinTwoSeconds`.
- `APartialRead_IsAssembledNotDropped` — serial endpoints deliver bytes in pieces and this is the most
  common real failure.
- `ATimeout_IsReportedAsAValueNotAsAHang`.

**Done when.** Three tests pass against a simulated endpoint.

---

#### T-081 — The third-party cable chips

| | |
|---|---|
| Size | M |
| Depends on | T-080 |
| Closes | — |
| ADR | ADR-0027 |

**Files.** new `AetherAprs.Android/Services/Transports/FtdiSerialDevice.cs`,
new `AetherAprs.Android/Services/Transports/Cp210xSerialDevice.cs`,
new `AetherAprs.Android/Services/Transports/IUsbSerialDeviceCatalog.cs`

**Do exactly this.**

1. Two more implementations behind `IUsbSerialDeviceCatalog`, which enumerates what is attached and picks
   the driver by vendor/product id from a table.
2. The core never names a serial class. Only the link construction does, which the architecture test below
   enforces.
3. If a chip is not recognised, the catalog reports "no device" — it does not guess a driver.

**Write these tests first.** `AetherAprs.Tests/Modems/Icom/UsbCatalogTests.cs`

- `AKnownVendorProductId_SelectsItsDriver`.
- `AnUnknownChip_IsReportedAsNoDevice`.
- `NoSerialClassEscapesTheTransportLayer` — source-text test in the `A004` style: no
  `CdcAcmSerialDevice` / `FtdiSerialDevice` / `Cp210xSerialDevice` symbol outside
  `Android/Services/Transports/`.

**Falsification.** If CDC-ACM works but third-party chips prove unreliable, ship CDC-ACM only and
document that third-party adapters are unsupported. That is a one-line scope reduction, not a design
change — record it in ADR-0027's Consequences.

**Done when.** Three tests pass, or the falsification is recorded and the two chip files deleted.

---

#### T-082 — USB permission through the one gateway

| | |
|---|---|
| Size | M |
| Depends on | T-005 … T-008 |
| Closes | — |
| ADR | ADR-0027 |

**Files.** `AetherAprs/Services/Platform/PermissionKind.cs`,
`AetherAprs.Android/Services/Platform/AndroidPermissionService.cs`,
`AetherAprs.Android/Services/Transports/IcomUsbTransport.cs`

**Do exactly this.**

1. USB device access is a **granted-by-intent** permission, not a runtime permission string. Add
   `PermissionKind.UsbDevice = <next explicit value>` and give it its true request shape in the table:
   no manifest permission, a `UsbManager.RequestPermission` pending intent instead.
2. Extend the gateway with that one mechanism. It is the same shape as `BatteryOptimization`: a platform
   intent whose answer arrives asynchronously, reported as a `PermissionRequestResult`.
3. Do **not** add a second prompt path. If the gateway needs a new arm, add the arm; the rule `A026` means
   there is nowhere else to put it.
4. Detach handling: when the device is removed, the session faults. It does not silently keep a dead
   handle. The port manager releases the session (T-001), so the fault is already handled correctly.

**Write these tests first.** Append to `PermissionSeamTests`

- `EveryPermissionKind_HasARequestShape` — the T-005 test now covers `UsbDevice` with no edit. Confirm it
  does.
- `AUsbPermissionAnsweredOutOfOrder_IsMatchedToItsRequest` — the single-flight trap (P3) proves the queue,
  not the ordering, is what protects this.
- `ADetachedDevice_FaultsTheSessionRatherThanHanging`.

**Do not.** Do not create `UsbPermissionHelper`. That is how the Bluetooth path happened.

**Done when.** Three tests pass, and `grep -rn "UsbManager.RequestPermission" AetherAprs.Android` matches
exactly one call site.

---

#### T-083 — The cable test

| | |
|---|---|
| Size | M |
| Depends on | T-080, T-082 |
| Closes | — |
| ADR | ADR-0027 |

**Files.** `AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs`,
`AetherAprs/Views/Pages/AddEditPortPage.axaml`

**Do exactly this.**

1. A "test cable" action that performs one CI-V round trip before the port is saved, and reports one of
   four distinct localized messages: no device, permission denied, not a CI-V radio, wrong baud rate.
2. Four outcomes, four keys, four assertions. Not one message with a variable interpolated in.
3. The four outcomes are a closed set on the view model — an enum with explicit values consumed by an
   exhaustive switch that produces the resource key.

**Write these tests first.** `AetherAprs.Tests/ViewModels/Pages/PortCableTestTests.cs`

- `EveryCableTestOutcome_ProducesItsOwnKey` — `[Theory]` over the four members.
- `EveryKey_ExistsInEveryTranslation` — `StringsResourceTests` already enforces key parity; this asserts
  the four keys are among them.

**Done when.** Both tests pass; the four messages are visibly different in the UI.

---

#### T-084 — The USB mapper branch and migration

| | |
|---|---|
| Size | S |
| Depends on | T-079, T-074 |
| Closes | — |
| ADR | ADR-0027 |

**Do exactly this.**

1. One new owned row for `IcomUsbLinkSettings`, one mapper branch, one EF migration.
2. **Review the generated migration.** Confirm no drop or rename. Stop and report if it proposes one.
3. The upgrade test: switching an existing Icom port from the network link to USB keeps its mode profile
   and TX timing intact. That is the acceptance criterion and it is a data test, not a UI test.

**Done when.** The switch test passes and no existing row changes.

---

#### T-085 — Serial and permission acceptance

| | |
|---|---|
| Size | M |
| Depends on | T-080 … T-084 |

**Files.** `AetherAprs.Tests/Modems/Icom/UsbAcceptanceTests.cs`

**Do exactly this.**

1. `ACivRoundTripOverCdcAcm_IsUnderTwoSeconds`.
2. `EachCableTestFailure_IsDistinct` — four cases, four messages.
3. `SwitchingLink_KeepsModeProfileAndTiming`.
4. `NoProductionFileOtherThanTheLinkConstructionNamesASerialClass` — the architecture test from T-081,
   re-asserted at phase level.

**Done when.** All four pass.

---

#### T-086 — Close M7

| | |
|---|---|
| Size | S |
| Depends on | T-079 … T-085 |

`README.md`: the Icom row gains "network or USB". Record the M7 gate and the third-party-chip outcome in
ADR-0027's Consequences.
