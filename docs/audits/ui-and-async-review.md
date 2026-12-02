<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# UI, patterns, wiring and async review

Second pass of Phase A: the small defects — UI duplication, conventions that only half hold,
wiring and lifetime, and async/threading hazards. The semantic review is in
`docs/audits/architecture-review.md`; all findings are rows in `docs/audits/deslop-ledger.md`
(this file explains them, the ledger is the index).

Baseline: `HEAD` = `b12d70d`, build clean, 3431 tests passing.

Two of the smell classes in `docs/prompts/deslop.md` do not cover this material, so this pass adds
two: **S9 — presentational duplication** and **S10 — async and threading hazards**. Both are named
in the ledger as additions to the prompt's taxonomy.

---

## 1. The presentational convention exists but is not applied

There is a shared-page-content component, a shared style set, and a shared empty-state style. The
first two are bypassed almost everywhere; the third is applied properly. That split is instructive:
the codebase does not lack conventions, it lacks the *habit* of using them, and nothing fails when a
page re-invents one.

### 1.1 Keyboard avoidance is live on exactly one page

`Behaviors/ScrollToFocusedControlBehavior.cs` keeps a focused field above the keyboard. It is
attached to exactly one place in the whole application: the `ControlTemplate` of
`Views/Components/ScrollablePageContent.axaml:18-25`.

| Consumer | How |
|---|---|
| `SettingsPage.axaml:39` → `:459` | wraps its content in `<components:ScrollablePageContent>` — **gets the behaviour** |
| `AddEditPortPage`, `BulletinsPage`, `DynamicBeaconingPage`, `MessagesPage`, `MessageTemplatesPage`, `ObjectsPage`, `PortsPage`, `SupportPage` | hand-roll `<ScrollViewer Classes="PageContent">` — **no behaviour** |

So the keyboard covers the field the operator is typing into on every form page except Settings —
including `AddEditPortPage`, which is the longest form in the app and the one with a save button at
the bottom. Commit `3ac6e34` ("fix(dialogs): keep template dialogs above the keyboard") fixed the
dialog case and left the page case, because the page case had no shared wrapper to fix.

The root cause is not the behaviour; it is that a 34-line control with one consumer exists and eight
pages that need it do not use it. Either the control becomes the only way a page scrolls, or it is
deleted and the behaviour is attached in a style. Leaving both is what produces "keyboard works on
Settings".

### 1.2 The shared list style is defeated by its own consumers

`Styles/CardStyles.axaml:31-33` sets a list's item spacing:

```xml
<Style Selector="ItemsControl.CardList > ItemsControl.ItemsPanel > StackPanel">
  <Setter Property="Spacing" Value="8" />
</Style>
```

All five consumers write their own panel, which overrides it:

| Page | `Classes="CardList"` | hand-written panel |
|---|---|---|
| `BulletinsPage.axaml` | `:50` | `:54` `<StackPanel Spacing="8"/>` |
| `MessagesPage.axaml` | `:36` | `:41` |
| `MessageTemplatesPage.axaml` | `:44` | `:48` |
| `ObjectsPage.axaml` | `:57` | `:61` |
| `PortsPage.axaml` | `:37` | `:42` |

The style is either redundant or dead. Today it is dead: every list defines its own
`ItemsPanelTemplate`, so a change to the shared spacing setter changes nothing. This is worse than no
style, because it advertises a convention that does not exist.

### 1.3 The list-state triple is re-invented per page

Every list page hand-writes the same three elements with three fresh property names:

```xml
<ProgressBar IsIndeterminate="True" IsVisible="{Binding IsLoading}" />
<TextBlock Classes="EmptyState" IsVisible="{Binding IsBulletinsEmpty}" />
<ItemsControl ItemsSource="{Binding Bulletins}" Classes="CardList" IsVisible="{Binding HasBulletins}" />
```

`BulletinsPage.axaml:39-51`. The same shape appears with `IsObjectsEmpty`/`HasObjects`,
`IsTemplatesEmpty`/`HasTemplates`, `HasConversations` (`MessagesPage.axaml:33,38`). Three booleans per
page describing one list state, mutually exclusive by hand, with no invariant that they are. The
`EmptyState` **style** is shared (12 uses) — so the visual token is centralised and the *state model*
is not, which is the opposite of what matters.

The target is a small `ListSurface` presentation model exposing one state — `Loading | Empty |
Populated` — and a control that renders it. That also deletes the `Has…`/`Is…Empty` pairs from every
ViewModel, where they are currently maintained as separate `[ObservableProperty]` fields that must
be updated together.

### 1.4 Converters are declared per page, not per application

`App.axaml` has no `Application.Resources` for converters. Nine converter declarations are spread
across two pages:

- `AddEditPortPage.axaml:25-27` — `EnumDisplayConverter`, `TypeNameToIsVisibleConverter`, `RssiFormatConverter`
- `SettingsPage.axaml` — `PositionFormatConverter`, `SsidConverter`, `ThemeModeConverter`, `TileSourceConverter`, `TimeRangeConverter`

Each page instantiates its own. Nothing prevents two pages declaring the same converter with
different parameter conventions, and a converter that gains state (a cache, a culture) would silently
be per-page. Two pages are fine today; the pattern is what is wrong, and it is a two-line fix
(`Application.Resources`) that must be done before a third page copies it.

### 1.5 The view dispatches on a type *name*

`Converters/UI/TypeNameToIsVisibleConverter.cs:13`:

```csharp
value is Type t && parameter is string name && t.Name == name;
```

Used six times to show or hide a whole form section:
`AddEditPortPage.axaml:104` (`AprsIsSettings`), `:136` (`KissSettings`), `:266` (`AfskSettings`),
`:171` (`TcpKissTransportSettings`), `:184` (`BluetoothLeKissTransportSettings`),
`:231` (`BluetoothClassicKissTransportSettings`).

This is the view half of the port-type finding (`C2-018`). Renaming `KissSettings` or moving it to
another namespace keeps the build green and makes a form section disappear — the converter compares
`Type.Name`, which is a string the compiler does not check. The replaceable shape is a view-model
projection (`IsAprsIsSectionVisible`) or a data template keyed on the settings record, so the view
never sees a type name.

### 1.6 Nine inline style blocks re-declare the same setters

| File | Inline styles | What they set |
|---|---|---|
| `AddEditPortPage.axaml:30-39` | 2 | `TextBox`/`ComboBox` `MinHeight=48`, `Margin=0,8,0,0` |
| `DynamicBeaconingPage.axaml` | 2 | repeated field metrics |
| `ObjectEditorPage.axaml` | 1 | same |
| `DownloadOfflineMapPage.axaml` | 1 | same |
| `SettingsPage.axaml` | 1 | same |
| `AprsIsFilterBuilderComponent.axaml` | 1 | same |

Touch target height is the accessibility-critical value here, and it is asserted per page rather
than once. A page that omits the block ships a 32 px field.

### 1.7 `PortItemViewModel` presents one state as four booleans

`ViewModels/Components/PortItemViewModel.cs`:

- `:96 StatusIsConnected => IsEnabled && State == Connected`
- `:99 StatusIsDegraded => IsEnabled && State == Degraded`
- `:105 StatusIsBusy => IsEnabled && !StatusIsConnected && !StatusIsDegraded`
- `:108 StatusIsStopped => !IsEnabled`
- plus `:60 StatusText`

`StatusIsBusy` is defined by *negating the other two*, so any future `PortSessionState` member —
`Reconnecting`, `WaitingForPermission`, `Draining` — is silently presented as "busy". The four flags
are then all raised together (`:216-219`), so they are one `OnPropertyChanged` fan-out pretending to
be four properties.

This is the same defect as the port type, at UI scale: a closed set flattened into booleans that
cannot absorb a new member. A `PortStatusPresentation` with one state and a `switch` that the
compiler checks is the same amount of code and cannot drift.

### 1.8 Five copies of the "safe `async void`" idiom

`MessageTemplatesPage.axaml.cs:79` and `:98`, `ConversationPage.axaml.cs:23`,
`AprsSymbolPickerComponent.axaml.cs:105` and `:149`. Each is an `async void` handler wrapped in
`try/catch` with a comment explaining that an unhandled exception would crash the app. Five copies of
one pattern, no shared helper; a sixth handler written without the `try` is one review comment away
from a crash on a device where nobody can see the stack trace.

The idiom belongs in one place — a `SafeFireAndForget`-style helper or an `AsyncRelayCommand`
boundary — so the wrapper is not a thing each author must remember.

### 1.9 Two dialog components and two ViewModels for one flow

`MessageTemplateDialogComponent.axaml` (81 lines) + `MessageTemplateDialogViewModel` (182) and
`MessageTemplateEditDialogComponent.axaml` (75) + `MessageTemplateEditViewModel` (165). Picking a
template and editing one are two steps of one flow, with duplicated field/validation plumbing
(`NameError`, `DestinationError`, `BodyError` in both). Not urgent, but it is the shape that grows.

---

## 2. Wiring and lifetimes

### 2.1 `ValidateScopes` cannot fire

`Factories/ServiceProviderFactory.cs:334-335` sets `ValidateOnBuild = true` and `ValidateScopes =
true`. `AGENTS.md` cites both as the reason an unregistered service fails at startup.

The registrations are **99 singleton, 13 transient, 0 scoped**. `ValidateScopes` exists to catch a
singleton capturing a scoped service; with no scoped registrations it has nothing to catch, and it
will never fail. `ValidateOnBuild` is real and does the work. So half of a documented guard is inert
— harmless today, but it means "we have ValidateScopes" is a false reassurance the moment someone
adds a scoped service and a singleton captures it (which the flag *would* catch, so it is a latent
safety net rather than a bug).

The genuine wiring observation is different: **the container is a static registry of 99 singletons**.
Everything is process-wide, constructed once, held forever. That is consistent with a single-head
mobile app and it is why `PortService` can hold both session owners (`PortService.cs:41-42`) without
anyone noticing a lifetime problem: there are no lifetimes. The seam defects in the architectural
review exist partly because nothing in the container forces a fact to have one owner.

### 2.2 Thirteen transients, all ViewModels

`:302-321`. Every one is an overlay page or dialog, "fresh each time". Correct as intent, and the
comments say so at each line. The standing rule it implies is unwritten: **a transient ViewModel must
never be captured by a singleton**, because that is a captive dependency. `ValidateScopes` cannot
report it (no scopes exist to compare against), so the rule is enforced by review only.

### 2.3 Startup composes the graph in two places

`Application.cs:78-81,114-117` decides which `appsettings*.json` files exist (inside `#if DEBUG`), and
`ServiceProviderFactory.cs:117-120` decides which of them to add to configuration (a second `#if
DEBUG`). Two independent decisions about one fact: in a Debug build one can load a file the other does
not describe. This is finding `S8-008` and it is a classic wiring bug — cheap to fix by having the
factory own the file list and the head pass nothing.

### 2.4 Culture is applied three times

`Application.cs:94`, `MainActivity.cs:214`, `App.axaml.cs:167`, with `new AndroidUiCultureProvider()`
constructed at both Android sites. Last writer wins, and the order depends on startup timing rather
than on a decision. Any of the three could be the one that matters on a given launch path.

### 2.5 The tile cache is plugged into a third-party sync callback

`App.axaml.cs:182`:

```csharp
OpenStreetMap.DefaultCache = ServiceProvider.GetRequiredService<DatabaseTileCache>();
```

`DatabaseTileCache` implements BruTile's `IPersistentCache<byte[]>`, whose `Find` is **synchronous**
and is called by BruTile on its tile-fetch path. See §3.1 for why that is also an async finding.

---

## 3. Async and threading hazards

The codebase is mostly disciplined here: `ConfigureAwait(false)` is used consistently, there are no
bare `new TaskCompletionSource<T>()` without `RunContinuationsAsynchronously`, no `Thread.Sleep` and no
`.Result`/`.Wait()` in production outside the deliberate cases below. The findings are therefore
specific rather than systemic, which is worth saying plainly.

### 3.1 Sync-over-async on the map tile path

`Data/MapTiles/DatabaseTileCache.cs:98-118`:

```csharp
public byte[]? Find(TileIndex index)          // BruTile IPersistentCache — synchronous
{
    try
    {
        return reader.QueryAsync(async (context, token) => { ... }, CancellationToken.None)
                     .GetAwaiter().GetResult();
    }
    catch (Exception exception)
    {
        logger.LogDebug(exception, "Could not read cached map tile ...");
        return null;
    }
}
```

Three problems in five lines:

1. **`GetAwaiter().GetResult()` on an EF Core query.** It will not deadlock (there is no
   `SynchronizationContext` on the BruTile thread), but it blocks a thread-pool thread per tile while
   an async DB round-trip completes. A map pan requests many tiles; the pool is the same pool every
   other continuation in the app runs on.
2. **`CancellationToken.None`.** A tile that is no longer needed cannot stop its query. Scrolling
   accumulates outstanding reads that nobody wants.
3. **`catch (Exception) → return null`.** A corrupt or locked database is indistinguishable from "this
   tile is not cached". The map appears to have no cache, silently, forever.

The interface is the constraint: BruTile's `IPersistentCache<T>.Find` is synchronous, so either the
cache is served from an in-memory layer on the tile path and the DB read happens ahead of it, or the
whole tile source is wrapped in an async adapter. What must not stay is a blocking DB call with an
uncancellable token and a swallow that erases the difference between "miss" and "broken".

### 3.2 `async void` inside a service

`Services/Transmission/BeaconTransmissionService.cs:180`:

```csharp
private async void OnBeaconRequested(object? sender, BeaconRequestedEventArgs e)
```

The body is wrapped in `try/catch (Exception)` — but the `catch` itself calls
`Strings.Format(...)` and `_beaconService.ReportBeaconTransmissionResult(...)`, either of which can
throw inside the handler, and an exception escaping an `async void` is raised on the
`SynchronizationContext` of the caller (here, whichever thread raised the beacon event), where nothing
observes it. It is also not awaited by the event source, so `StopAsync` cannot know whether a beacon
is in flight. Views are expected to use `async void` for handlers; a **service** is not.

### 3.3 Fire-and-forget with ownership of a disposable

`Services/Location/LocationTrackingService.cs:150-169`:

```csharp
staleCancellation.Cancel();
_ = Task.Run(async () =>
{
    if (staleLoop is not null)
    {
        try { await staleLoop.ConfigureAwait(false); }
        catch (Exception ex) { _logger.LogError(ex, "Stale location update loop ended with an error"); }
    }
    staleCancellation.Dispose();
});
```

`_ = Task.Run(...)` is not tracked. If `Dispose()` throws (it can, if a registration callback is
running), the task faults and nothing observes it — no `await`, no continuation, no log. And the
*ordering* between "cancel the loop" and "dispose its CTS" is now decided by thread-pool scheduling
rather than by the code. The comment above it says the old loop must never see a disposed CTS; the
`Task.Run` does not guarantee that, it merely makes it very likely.

The fix is to await the retirement inside the same method (`await staleLoop` then `staleCancellation.Dispose()`),
or to route it through `SerializedWorkQueue`, which already exists and is already the app's pattern
for exactly this.

### 3.4 Blocking a dispose path on a thread-pool task

`AetherAprs.Android/Services/Platform/AudioStreamService.cs:80` starts the capture loop with
`Task.Run(() => CaptureLoopAsync(...))`, and `:123` stops it with
`captureTask?.GetAwaiter().GetResult()`. Stopping audio blocks the caller on a thread-pool task; if the
capture loop is itself waiting on a continuation that needs the pool, the stop is bounded only by the
pool's willingness to schedule it. The same file already uses `Task.Run` at `:152` for a read, so the
pattern is not unconsidered — it is unscoped.

### 3.5 Ten `#pragma warning disable` in the Android head

`CA1422` ×4, `CA1416` ×1, `CS8602` ×2, one combined, across five files. The `CA1422`/`CA1416` ones are
API-level guards that were suppressed rather than expressed; two are `CS8602`, which is the nullable
state that `T7-001` already lists. A suppression without an expiry comment is a finding in the file
that will still be there in a year.

### 3.6 What is genuinely healthy (recorded so it is not re-opened)

- No `Thread.Sleep` in production (`AetherAprs.Tests/Helpers/UiThreadPump.cs:69` is test-only).
- No bare `TaskCompletionSource<T>()` — every one passes `RunContinuationsAsynchronously`.
- `ConfigureAwait(false)` is consistent in services.
- `SqliteRuntimeWriter`'s worker cannot be killed by a command: both `IWriteCommand` implementations
  catch, and `RecordDuration`/`Count` swallow by design so a telemetry observer cannot stop the
  writer. The bounded channel is drained on `StopAsync` and `Dispose` waits with a documented 5 s
  bound. This is the best-behaved concurrency code in the project and should be the model for §3.3.
- The architecture suite already forbids `Dispatcher.UIThread` outside `Services/UI/` (`A002`), and
  only two production sites use it, both inside that boundary.

---

## 4. What to fix, in order, and what to delete

Ordered so each step is independently reviewable. None of these is worth doing before the three
semantic seams; these are the "while you are in there" set.

| # | Change | Closes | Size |
|---|---|---|---|
| 1 | Make `ScrollablePageContent` the only page scroller (or delete it and attach the behaviour in a style); convert the eight raw pages | S9-001 | S |
| 2 | One `ListSurface` presentation state (`Loading`/`Empty`/`Populated`) + control; delete the per-page `IsXEmpty`/`HasX` pairs | S9-003 | M |
| 3 | Move converters to `Application.Resources`; delete the nine per-page declarations | S9-004 | S |
| 4 | Replace `TypeNameToIsVisibleConverter` with a view-model projection (lands with the `PortType` enum) | S9-005 | S |
| 5 | Make `PortItemViewModel` present one state instead of four booleans | S9-007 | S |
| 6 | Delete the dead `CardList` spacing style, or make the pages stop overriding it | S9-002 | S |
| 7 | One `SafeFireAndForget` boundary for the five `async void` handlers | S9-008 | S |
| 8 | One shared field-metric style block; delete six inline copies | S9-006 | S |
| 9 | In-memory tile layer on the BruTile path; DB read ahead of it, cancellable, and a miss that is distinguishable from a failure | S10-001 | M |
| 10 | `BeaconTransmissionService.OnBeaconRequested` stops being `async void` | S10-002 | S |
| 11 | Location loop retirement awaited instead of `_ = Task.Run` | S10-003 | S |
| 12 | Audio capture stop awaited instead of `GetAwaiter().GetResult()` | S10-004 | S |
| 13 | Each Android `#pragma` either expressed as a guard or given an expiry comment | S10-005 | S |
| 14 | One owner for the appsettings file list and one for culture | S8-008, S8-009 | S |

Steps 1, 3, 6 and 8 are each one sitting and remove code. They are the cheapest visible improvement
in the whole review, and they are the ones most likely to be skipped in favour of the interesting
architectural work.

---

## 5. Summary

- **UI**: conventions exist (`ScrollablePageContent`, `CardList` spacing, `EmptyState`) and are used
  unevenly — one page gets the keyboard fix, five pages defeat the list style, every page re-invents
  the list-state triple, two pages declare converters locally. The pattern is duplication by
  omission, not by disagreement.
- **Patterns**: one closed set flattened into four booleans (`PortItemViewModel`), one view section
  keyed on a type *name*, five copies of one `async void` idiom.
- **Wiring**: 99 singletons and no scopes, so lifetime discipline is convention only and
  `ValidateScopes` cannot fire; the appsettings and culture decisions are each made twice.
- **Async**: four specific sync-over-async or untracked fire-and-forget sites, all narrow; the
  concurrency core (`SqliteRuntimeWriter`) is genuinely well built and should be the model the other
  four follow.
