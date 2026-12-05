<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0036: Verify the release artifact at two altitudes

## Status

Accepted — 2026-12-05

## Context

The `v0.2.0-alfa.6` release crashed at boot on first launch. Nothing in the pipeline could have
noticed: the suite is 3 400 owner-level unit tests plus 170 static architecture tests, and the one
job that touched a device built **Debug** and asserted only that `pidof` still returned a process
id. That assertion could not fail. `App.RunStartupAsync` catches every exception from the startup
sequence and logs it (`App.axaml.cs`), `AppDomain.UnhandledException` and
`TaskScheduler.UnobservedTaskException` are both hooked to log and never terminate, and a required
step that fails stops the sequence but leaves the process alive. A blank screen and a healthy
process are therefore the same observable from outside.

Two properties of a release are invisible to every test altitude the project had. Release compiles
out `#if DEBUG` regions and, at the time, turned on `PublishTrimmed`, `PublishReadyToRun` and
`PublishReadyToRunComposite`; a Debug build never exercises any of them, and no test ran the
container built from the release property set. And the composition of the graph — every registration
present, every service resolvable *and usable*, the nine startup steps in order — was never exercised
end to end: `ValidateOnBuild` proves a constructor is satisfiable, not that the object works, and
`ServiceProviderFactoryTests` resolves five services.

The project deliberately has no desktop head: `AetherAprs` is a class library and the Android project
is the only executable. That removes the usual "run the app on the CI machine" escape hatch, so the
verification has to be built from two different altitudes, each covering what the other cannot.

## Decision

Boot is verified at two altitudes, and both run on every pull request that can reach the shipped APK
plus every release tag.

**Altitude 1 — composition boot in-process.** `AetherAprs.Tests/Headless/HeadlessBootTests.cs` builds
the real container through the shipped `ServiceProviderFactory.CreateServiceProvider`, with a real
`IAppDataDirProviderService` over a temporary directory seeded with the shipped `appsettings.json`,
runs the real `IApplicationStartup` sequence, and asserts on the resulting `StartupReport` — not on a
process staying alive. It additionally lays out the real `MainView` in an Avalonia headless window,
asserts no `ViewLocator` placeholder rendered, and parses the shipped `App.axaml` so a missing style
resource fails in the suite rather than on a device. Failure-path coverage is part of the same file: a
settings document from a newer schema must boot read-only, and a corrupt one must be quarantined and
still boot.

The UI-driving tests in the same altitude (`AppShellTests`, `AppSettingsTests`, and the harness in
`AppHarness.cs`) go one step further: they tap tabs, click checkboxes and type into fields through
Avalonia's real pointer and keyboard pipeline, then assert on the rendered tree and on the settings
file the application wrote. They run on `net11.0` desktop CoreCLR inside the ordinary
`dotnet test AetherAprs.Tests` invocation, alongside the unit tests, and they register **no** platform
services: every port resolves to the core NoOp default. That is the deliberate boundary — altitude 1
answers "does the interface and the wiring work", altitude 2 answers "does the shipped Android package
boot". Because Avalonia allows one `Application` per process and `DialogHost` registers identifiers
globally, these tests belong to a collection marked `DisableParallelization`; nothing else in the suite
is slowed by them.

**Altitude 2 — the release artifact on an emulator.** `.github/workflows/e2e-boot.yml` publishes the
APK through the same `.github/scripts/build-release-apk.sh` the release uses, so the Release-only
code paths and the packaged IL are the ones under test. It installs that signed package on an
x86_64 API 34 emulator and
runs `.github/scripts/android-boot-check.sh`, which requires four independent facts: the launcher
activity is resumed, the shell rendered at least one frame, the application persisted a
`SchemaVersion`-stamped settings document to its external media directory, and logcat holds no fatal
exception, ANR or native crash. It polls to a deadline instead of sleeping, and uploads the device log
on failure.

`ANDROID_RID` on the release script is the single knob the emulator job turns: it defaults to
`android-arm64` so a release still ships the arm64 package, and the E2E job sets `android-x64`
because an emulator cannot install an arm64 APK. Nothing else about the Release configuration changes.

`BootWorkflowTests` polices the contract statically: the job must not build Debug, must not disable
build switches that change what is compiled, must not use `pidof`, must poll, must install the
signed artifact it located,
and must upload the device log.

## Alternatives considered

- **Emulator only.** A single job is simpler, but it reaches the device after a build on every pull
  request, costs a fixed emulator boot per change, and reports one opaque failure that cannot say
  which startup step broke. It also cannot exercise the failure paths (newer schema, corrupt file)
  without physically corrupting device storage.
- **Headless only.** No emulator minutes and it names the failing step, but it runs on CoreCLR for
  `net11.0` with the Debug property set. It can never observe the Android platform adapters, the
  packaged IL, or anything a Release-only compilation removes.
- **Keep the `pidof` smoke test and add assertions to it.** The assertion is the problem, not its
  strength: the process survives every startup failure by design, so no check layered on liveness
  can detect one.
- **Generate a compiled EF model so trimming could not remove migrations.** A real fix for the
  migrations, but it does not cover the anonymous column types inside them, and it still leaves the
  rest of the startup path subject to a linker that already shipped one crash.
- **Keep trimming and root the assembly.** Equivalent to not trimming: it preserves every type the
  application has, so the linker removes nothing while still running. Stating it as
  `PublishTrimmed=false` says the same thing directly.
- **Add a desktop head to run on the CI machine.** Rejected earlier for scope; it would also test a
  property set and a platform the project does not ship.

## Consequences

- A regression that only appears in a Release compilation, or in the packaged Android app, fails on
  the pull request that introduces it, at the cost of one emulator job for changes under
  `AetherAprs/**` and `AetherAprs.Android/**`.
- A broken startup step fails a fast in-process test that names the step, so the common failure is
  diagnosed without reading a device log.
- The emulator runs the x86_64 package while a release ships arm64, so the two altitudes can disagree
  about architecture. This is accepted rather than mitigated: the application has no CPU-architecture
  specific code, and every native dependency it takes (SQLite, Skia, the Android platform bindings)
  ships both ABIs from the same package version. Should that stop being true — a native library
  compiled for one ABI only, or an ISA-specific optimisation — the emulator job silently stops
  covering the shipped package and a device run of the signed arm64 APK becomes mandatory.
- The first run of the emulator altitude paid for itself immediately: it reproduced the crash that
  motivated this ADR. EF finds migrations by scanning the assembly for `Migration`-derived types and
  reads each one's column names by reflecting over the anonymous types its generated code passes to
  `CreateTable`. Nothing names either, so the trimmer removed both. The release reported zero pending
  migrations and died on the first query with `SQLite Error 1: 'no such table: BeaconConfigs'` inside
  `Application.OnCreate`, before any window existed.
- Trimming is now off entirely rather than worked around. Keeping the linker and rooting the assembly
  would have kept every type the application has, which does not trim anything: it disables the linker
  through a descriptor while still paying for it. Rooting only the migrations was tried and is not
  sufficient, because the column types live in the global namespace under compiler-generated names
  that cannot be written down. ReadyToRun and Native AOT were both measured and are not alternatives:
  the Android SDK disables ReadyToRun when trimming is off (`XA0119`) and fails with "Writing
  mixed-mode assemblies is not supported" if forced, and EF Core marks `DbContext`, `Migrate` and
  `GetPendingMigrations` as `RequiresDynamicCode` and states that migrations are unsupported under
  Native AOT. A release is therefore a plain JIT build of the same IL the test suite runs, and the
  boot job is what proves the packaged APK starts.
- `HeadlessBootTests` starts real background consumers (`PacketIngestPipeline`, `DigipeatRouter`,
  `DatabaseMaintenanceWorker`, `StorageHealthMonitor`) and disposes the container at the end of each
  test. It boots a real SQLite database per test, so the file is roughly a second slower than a unit
  test and must not be parallelised against itself over one directory.
- The E2E job depends on KVM being available on the runner. When it is not, the emulator fails to
  boot and the job is red for an infrastructure reason, not a product one; the log upload is what
  makes that distinction visible.
- This adds two minutes of emulator time to a pull request that touches application code, which is
  the price of the only check that can catch the failure that shipped.

## Revisit if

- A release still crashes at boot after both altitudes pass, which would mean the divergence is in
  the arm64 package or the install/upgrade path rather than in startup — the first candidate is then
  the architecture gap the x86_64 emulator leaves open.
- A native dependency starts shipping a single ABI, or an architecture-specific optimisation is
  introduced, at which point the x86_64 emulator no longer represents the shipped package.
- An on-device instrumentation harness (AndroidJUnitRunner or Appium) becomes available, which could
  assert on UI content instead of activity state and frame counts.
- The project gains a desktop head, at which point the headless altitude can boot the same head the
  release uses and the emulator job can be reserved for platform-specific behaviour.
