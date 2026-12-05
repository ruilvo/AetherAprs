<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# AetherAprs

Android APRS client: Avalonia 12 UI + CommunityToolkit.Mvvm on .NET 11, EF Core/SQLite,
Bluetooth and audio KISS transports. The supported head is Android only.

## Commands

```powershell
dotnet restore AetherAprs.slnx
dotnet build AetherAprs.slnx                       # 0 warnings is the bar: TreatWarningsAsErrors

dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj                       # full suite
dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --filter "FullyQualifiedName~AetherAprs.Tests.Architecture"
dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --filter "FullyQualifiedName~StringsResourceTests"
dotnet test AetherAprs.Tests/AetherAprs.Tests.csproj --filter "FullyQualifiedName~HeadlessBootTests"
# add --no-build after a successful solution build
```

`HeadlessBootTests` boots the shipped composition: the real `ServiceProviderFactory`, the
real `IApplicationStartup` sequence, a real SQLite database in a temporary directory and
the real `MainView` in a headless window. It is the only in-process test that would fail
when a startup step breaks, because `App.RunStartupAsync` catches every failure and logs
it instead of terminating the process (ADR-0036).

`AetherAprs.Tests/Headless/AppHarness.cs` drives the running app the way an operator
does: `TapTab`, `TapText`, `Tap` and `ReplaceText` go through Avalonia's real pointer and
keyboard pipeline, and the settings tests assert both on the snapshot and on the file the
app wrote. These run on desktop CoreCLR in the normal `dotnet test` run and register **no**
platform services, so every port falls back to the core NoOp default. That is the boundary:
they prove the UI and the wiring, not the Android implementations. They share one
process-wide `Application`, so every headless class is in the `HeadlessUiCollection`
collection, which is marked `DisableParallelization`. A new headless test must join it;
a window or dialog host a test leaves open makes the next test fail with
"Multiple viable DialogHosts" rather than with its own assertion, so close what you show.

The release artifact itself is exercised by `.github/workflows/e2e-boot.yml`, which
publishes through `.github/scripts/build-release-apk.sh` (Release configuration) for the
emulator's `android-x64` RID and runs
`.github/scripts/android-boot-check.sh`. That script requires the launcher activity to be
resumed, frames to have been drawn, a `SchemaVersion`-stamped settings document to be
persisted, and logcat to hold no fatal exception. Set `ANDROID_RID` to override the
script's default `android-arm64` when publishing for an emulator.

The Release APK is not trimmed and not precompiled. Trimming removed the EF migrations
and the compiler-generated column types they carry, which crashed the release at boot;
ReadyToRun cannot be enabled without trimming on Android (`XA0119`), and Native AOT
cannot run EF migrations at all. Do not reintroduce `PublishTrimmed`, `PublishReadyToRun`
or `PublishAot` without proving the app still boots on the emulator job.

Deploy to a connected device (this is the run shape `.vscode/tasks.json` uses; there is no
desktop head and no `dotnet run`):

```powershell
dotnet build --no-restore -t:Run AetherAprs.Android/AetherAprs.Android.csproj -p:TargetFramework=net11.0-android -p:Configuration=Debug
```

Release packaging derives the version from a git tag; never hand-publish a signed APK
(the `_RequireTagVersionForSignedPackage` target fails with `APRS0001` otherwise):

```bash
bash .github/scripts/build-release-apk.sh --dry-run   # prints the publish command
bash .github/scripts/extract-version.sh v1.2.3        # tag -> version_code / version_name
```

`pre-commit run reuse-lint-file --all-files` is the license-header gate CI runs.

## Projects

- `AetherAprs/` — class library, no `Program.cs` and no desktop runner. `App.axaml.cs`
  builds the container, applies the theme, then runs the startup sequence.
  `InternalsVisibleTo("AetherAprs.Tests")`.
- `AetherAprs.Android/` — the only head: `MainActivity.cs` (permissions, back handling,
  deep links), `Application.cs` (`AndroidApp : App`, overrides platform services),
  adapters under `Services/Platform|Transports|Bluetooth`.
- `AetherAprs.Tests/` — xUnit v3 on Microsoft.Testing.Platform (`OutputType=Exe`,
  `UseMicrosoftTestingPlatformRunner`), NSubstitute. Compiles selected Android
  transport/platform helpers in directly (see `<Compile Include>` in the csproj) so they
  are testable without a device.

## Architecture tests are the real spec

`AetherAprs.Tests/Architecture/` scans the production source *text* of `AetherAprs/` and
`AetherAprs.Android/` (excluding `obj/`, `bin/`, `Data/Migrations/`). They will fail on
symbols anywhere in code, so check them before restructuring:

- `A001` no `AppDbContext`/`IDbContextFactory`/`Set<`/`SaveChanges` outside the `Data/`
  service files and the composition root.
- `A002` no `Dispatcher.UIThread`/`Avalonia.Threading` outside the UI adapters
  (`Services/UI/`, one behavior).
- `A004`/`A005` modems are constructed and held only by the modem factory and
  `PortSessionManager`.
- `A007` `Channel.CreateBounded` only in files that own the consumer and drop policy.
- `A008` hold a keep-alive *reason*; never name `IForegroundService` from feature code.
- `A009` settings documents are bind-only; everyone else reads the immutable snapshot.
- `A010`/`A011`/`A012` startup steps, `BuildServiceProvider` and static lookups exist only
  in `Factories/` (and `DesignData.cs`).
- `A014`–`A019` Android: every `[Activity]`/`[Service]`/`[Receiver]` needs `Exported=`,
  `PendingIntent.Get*` needs `Immutable`, no `.Acquire()` wake lock without timeout,
  `BLUETOOTH_SCAN` must keep `neverForLocation`, and the manifest must declare the
  foreground-service and notification permissions.
- `DependencyDirectionTests` forbids Avalonia/ViewModel/`ObservableCollection` names in
  `Configuration/`, `Data/`, `Models/`, `Services/` (except `Services/UI/`).

`ArchitectureBaseline.Entries` is empty on purpose. Fix a violation; never add an entry to
make a new one pass. Several tests also assert on shipped text — `.github/workflows/*.yml`
step names, `HomePage.axaml` bindings, `Styles/SnackbarStyles.axaml` setters, the
`locales_config.xml` locale list — so renaming or trimming those breaks the build.

`VersionScriptTests`/`SbomTests` shell out to `bash`/`python3` and self-skip when those are
missing, so a green local run may not have exercised the release scripts.

## Architecture decisions

`docs/adr/` holds one file per decision, and `docs/ROADMAP.md` is the narrative that sequences
the work. ADR-0001 fixes the format, and `AdrCorpusTests` enforces it, so the rules below are a
build gate rather than a style note:

- The file is `NNNN-kebab-case-title.md`, numbered from `0001`. Numbering is append-only: never
  renumber or delete, and never rewrite an ADR to record a different decision. Add a superseding
  ADR and change the old one's status to `Superseded by NNNN`.
- The heading is `# ADR-NNNN: <title>`, and the six MADR sections — Status, Context, Decision,
  Alternatives considered, Consequences, Revisit if — appear in that order, none of them empty.
- Status is one of `Proposed`, `Accepted`, `Rejected`, `Deprecated`, `Superseded by NNNN`, dated
  `YYYY-MM-DD` unless it is still a proposal.
- A new ADR needs a row in the roadmap's ADR index and an update to the `Decisions` count in its
  header. The index repeats the title the ADR itself states; when the two disagree, the ADR wins
  and the roadmap is what gets fixed.
- Every `ADR-NNNN` citation in `docs/`, `README.md` and this file must resolve to a file.
- An ADR whose work is **not implemented** may be edited to stay true to the current code: for
  example, removing a serialization mechanism that ADR-0033 deleted. Record the edit in Context.
  Once the decision is implemented the file is append-only; only a new superseding ADR may change
  it.

Write the ADR in the change that makes the decision, not after it. If a decision is expensive to
reverse — a renamed port type, a replaced audio abstraction, a reverse-engineered protocol — it
needs an ADR with the alternatives that lost, because the code records *what* was chosen and never
*why*.

## Wiring

- `Factories/ServiceProviderFactory.cs` is the single composition root: every registration
  lives there and the container is built with `ValidateOnBuild`/`ValidateScopes`, so a new
  service that is not registered fails on startup. Android replaces core services explicitly
  through `CoreServiceOverrides.Replace` in `AndroidApp.OverrideCoreServices`; additive
  registrations go in `RegisterPlatformServices`.
- `Factories/StartupStepFactory.cs` owns the startup order (database → settings → ports →
  permissions → location → maintenance → storage → consumers → sessions). Nothing else may
  declare a step.
- Outbound traffic goes through `IOutboundBroadcast` (records history and transmits in the
  order the traffic type requires). Inbound: `PacketIngestPipeline` → `PacketStorageService`;
  reads: `PacketQueryService`. Feature code never touches EF directly.
- `ViewLocator.cs` is an explicit `ViewModel` → `View` switch. A ViewModel rendered through a
  data template without an entry renders the "missing view" placeholder text.

## Conventions that break builds

- `Directory.Build.props` pins `AnalysisLevel` to `11.0-Recommended`. Do not set `latest`:
  analyzer drift turned green builds red before.
- `AvaloniaUseCompiledBindingsByDefault` is on: every AXAML binding needs `x:DataType`.
- `ImplicitUsings` is disabled in all four projects — add each `using`. File-scoped
  namespaces; explicit types (`var` is off in `.editorconfig`); `_camelCase` private fields;
  `Method_Condition_Expectation` test names.
- One primary type per file, file name = type, namespace = folder path. The architecture
  baseline keys violations on the file name, so a renamed type must move with its file.
- Package versions belong only in `Directory.Packages.props`; `PackageReference`s carry none.
- A new setting needs the binding document (`Configuration/Settings/Documents/*`), the
  immutable snapshot, and the compiled default. Renaming/retyping/moving a persisted
  property also needs a bump of `SettingsSchema.CurrentVersion` plus an `ISettingsMigration`,
  otherwise existing files silently lose the old value.
- Settings JSON is source-generated (`SettingsJsonContext`); new serializable types must be
  registered there.
- Schema changes: migrations live in `AetherAprs/Data/Migrations`, generated with the pinned
  `dotnet-ef` local tool (`dotnet tool restore` first). The app applies them on startup and
  keeps a `.pre-migration.bak` copy, so a migration must be safe for an existing database.
- Persist timestamps as `DateTime` UTC: records are written from
  `DateTimeOffset.UtcDateTime` and read back with `Kind=Utc`
  (`UtcDateTimeValueConverter` throws on a `DateTimeKind.Local` value). Compare and query
  with the UTC `DateTime`, not with a `DateTimeOffset`; keep protocol time separate from
  receipt time.

## Typing and shape rules

`docs/prompts/deslop.md` is the work order for removing accumulated drift (duplication, stringly
types, god files, helper sprawl). Read it before any structural refactor. The rules below are the
standing gates; they apply to every change, not only to cleanup slices.

- A `string` that can only hold one of a known set is an `enum` or a sealed hierarchy. String
  literals for a closed set exist in exactly one file: the mapper that translates to storage
  (`PortRecordMapper` owns `"aprs-is"`, `"kiss"`, `"afsk"`, `"tcp"`, `"bt-spp"`, `"ble"`).
- Every enum that is persisted or transmitted declares explicit numeric values plus a test
  asserting the mapping, so reordering members can never change a stored value.
- No primitive obsession across a method boundary: a raw `int`/`double`/`string`/`bool` carrying a
  domain meaning (frequency, baud, callsign, port id, latitude) is a validated value object. Two
  adjacent `string` or `bool` parameters are a finding — the caller can swap them silently.
- No `Dictionary<string, …>` as a model: it may not be returned from a service, passed between
  services, or bound to a ViewModel. Convert to a record at the serialization edge.
  `Dictionary<string, object>` is never acceptable.
- No `object`, `dynamic`, `Type.GetType`, or `Activator.CreateInstance` in `Services/`,
  `ViewModels/`, `Models/`, `Modems/`, `Transports/`. Composition root, JSON contexts and mappers
  only, each with a comment naming why the type system cannot express it.
- Switch over a closed set exhaustively, or throw `ArgumentOutOfRangeException` in the `default`
  arm. A `default` that returns a fallback silently absorbs the next member someone adds.
- A `bool` parameter that selects behavior is two methods or a small enum.
- Parse, don't validate: a validated value is passed as a type that proves it (`TryCreate`), not
  re-checked by every caller.
- Classes and records are `sealed` unless designed for inheritance.
- An interface earns its existence through two real implementations or by marking a boundary the
  architecture rules name. A single-implementation wrapper is deleted, not kept.
- When a concept has one authoritative home, delete the other one in the same change. Do not mark
  it `[Obsolete]`, do not leave a forwarding shim — there is no external consumer of this library.
- A default value has one home: the settings type's `Default*` constant or the type's factory.
  Every other class reads that home; a literal that repeats a default is a finding. Tests pin the
  default by reading it, not by restating its value.

## Localization and licensing

- All user-facing text is localized: `{loc:Loc Key}` in AXAML, `Strings.Get`/`Strings.Format`
  in C#. A new key must land in `Strings.resx` **and** every `Strings.*.resx`, with identical
  key sets and identical format arguments — `StringsResourceTests` enforces both.
- A new language also needs a `<locale>` in `AetherAprs.Android/Resources/xml/locales_config.xml`
  (`LocaleConfigTests`).
- Every new file needs REUSE-accepted SPDX metadata: a header for commented formats
  (code and AXAML `GPL-3.0-or-later`, docs `CC-BY-SA-4.0`, config files follow their
  neighbours), a `.license` sidecar for JSON.

## Working notes

- `opencode.json` references the sources for Avalonia, Material.Avalonia, Mapsui, BruTile,
  Geo, Stateless, Xaml.Behaviors and xUnit; check them before guessing an API.
- Commits follow `type(scope): summary` (`fix(bluetooth):`, `refactor(viewmodels):`,
  `delete(docs):`).
- Never log credentials, message text, raw frames or exact positions; log structured
  `ILogger<T>` events, never `Debug.WriteLine`.
