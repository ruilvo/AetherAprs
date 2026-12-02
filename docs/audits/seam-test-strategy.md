<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# A test strategy for the seams

`docs/audits/architecture-review.md` argues that the defects this project actually suffers from are
**seams**: two components holding the same fact and disagreeing. This document is the test strategy
for that class of defect. It is written to be adopted incrementally — each section produces tests
that pass today or fail for a reason you can name.

Baseline: `HEAD` = `b12d70d`, 3431 tests, 0 failures.

---

## 1. Why 3431 tests cannot see this, in one example

`AetherAprs.Tests/Services/Ports/PortServiceTransportFaultTests.cs` is the closest existing test to
the highest-severity defect in the codebase. It builds the real `PortService`, the real
`SessionCoordinator`, and the real `PortSessionManager`, raises a transport fault from a scripted
modem, and asserts:

```csharp
Assert.Equal(portId, args.PortId);
Assert.Same(expected, args.Exception);
```

It proves **attribution**. It does not ask what the system then believed. The defect
(`docs/audits/deslop-ledger.md` `C2-001`) is that after this exact event, the coordinator reports
`Connected` while no transport is open. Both owners were constructed. Both were exercised. Nothing
compared them.

That is the shape of every seam bug: the setup is already there and the *assertion* is at the wrong
altitude.

**The rule this document adopts:**

> A seam test constructs **both real owners** and substitutes only **below** the seam. Its assertion
> is about the two owners' **agreement**, never about one owner's internal behaviour.

Which follows from the inverse rule, which is why the suite is green:

> An owner test substitutes the *other* owner. That is what makes it blind to disagreement.

---

## 2. The four test altitudes

The suite needs all four, and it has one and a half.

| Altitude | What it constructs | What it can catch | Current state |
|---|---|---|---|
| **Unit / owner** | one type, everything else faked | logic errors inside one type | **3340+ tests — very strong** |
| **Seam** | two real owners, fake below | disagreement between owners; wrong direction of information | **absent** (the closest one is a plumbing test) |
| **Composition** | the real container, fake platform edge | unregistered service, wrong wiring, startup order | **partial** — `ValidateOnBuild` catches registration; `/Headless` and `/Factories` cover some |
| **Static / architecture** | source text | a second owner being *written* | **strong** — `A001`–`A019`, 149 tests |

The seam altitude is the gap. It is also the cheapest to fill, because the harness already exists:

| Helper | Location | What it gives a seam test |
|---|---|---|
| `TestPortService.CreateRuntime` | `Helpers/TestPortService.cs` | the real `PortService` + `SessionCoordinator` + `PortSessionManager` wiring in one call |
| `TestSessionManager.Create` | `Helpers/TestSessionManager.cs` | the real manager around a fake modem factory (deliberately, per its doc comment) |
| `ScriptedPortModem` | `PortServiceTransportFaultTests.cs:121` | raise `ReceiveError` / `PacketReceived` on demand |
| `TestClock` | `Helpers/TestClock.cs` | the `TimeProvider` the coordinator already reads, so backoff and deadlines are deterministic |
| `TempAppDatabase` | `Helpers/TempAppDatabase.cs` | a real SQLite file, real migrations |
| `UiThreadPump` / `SynchronousUiDispatcher` | `Helpers/` | deterministic `IUiDispatcher` |
| `RecordingLogger<T>` | `Helpers/RecordingLogger.cs` | assert *which* structured event fired, not just that one did |
| `TestTimeouts.TestTimeout` | `Helpers/` | one bound for every seam wait |
| `FakeMessageOutbox` | `Helpers/FakeMessageOutbox.cs` | the messaging seam below the store |

Nothing has to be built. What has to change is what a test asserts, and where it sits.

---

## 3. Five seam patterns

Each pattern is a template to be reused, not a one-off test.

### P1 — The agreement assertion

Two real owners; assert their projections agree after every observable transition.

```csharp
// AetherAprs.Tests/Seams/PortSessionSeamTests.cs
public sealed class PortSessionSeamTests
{
    [Fact]
    public async Task TransportFault_CoordinatorAndManagerAgreeThePortIsDown()
    {
        // arrange: real PortService + SessionCoordinator + PortSessionManager
        await using PortRuntime runtime = await StartKissPortAsync();
        ScriptedPortModem modem = runtime.Modem;

        // act: the transport dies
        modem.RaiseReceiveError(new IOException("socket lost"));
        await runtime.WaitForStatusAsync(PortSessionState.Degraded);

        // assert: the two registries cannot disagree
        AssertAgreement(runtime, portId);
    }

    private static void AssertAgreement(PortRuntime runtime, Guid portId)
    {
        PortSessionStatus status = runtime.Coordinator.FindStatus(portId);
        bool managerSaysLive = runtime.Manager.IsRunning(portId);

        // The invariant: exactly one of these is true, and "degraded" means not live.
        bool coordinatorSaysLive = status.State == PortSessionState.Connected;
        Assert.Equal(coordinatorSaysLive, managerSaysLive);
    }
}
```

`AssertAgreement` is the reusable part. Every transition in `PortSessionTests` (start, stop, fault,
reconnect, cancel, dispose) calls it. **This single helper would have caught `C2-001`, `C2-002` and
`C2-003`.**

### P2 — The fault-injection ladder

Enumerate every failure point at the bottom of a seam, and assert **one** top-level outcome for all of
them. This is the pattern that makes the "two permission paths" class of bug impossible.

```csharp
// Every way a Bluetooth connect can fail to get permission must produce
// exactly one PermissionRequestResult, never an exception and never a second path.
public static TheoryData<string> PermissionFailures => new()
{
    "denied", "permanently-denied", "abandoned", "timeout",
    "granted-while-dialog-open", "activity-destroyed", "already-granted",
};

[Theory, MemberData(nameof(PermissionFailures))]
public async Task EveryBluetoothPermissionOutcome_ProducesOneResult(string scenario)
{
    PermissionHarness harness = PermissionHarness.For(scenario);
    PermissionRequestResult result = await harness.RequestBluetoothAsync();

    Assert.Equal(scenario, result.Scenario);          // one classification
    Assert.Equal(1, harness.PromptHost.ShowCount);    // one prompt
    Assert.Equal(1, harness.Attention.ReportCount);   // one report
}
```

A ladder is only useful if it is **complete**: adding a rung is the first step of fixing any seam bug
you find.

### P3 — The single-flight trap

Where an invariant is "only one of these may be outstanding", encode it in the **fake**, so any
second path fails the test automatically.

```csharp
/// <summary>A prompt host that fails if a second prompt is shown before the first is answered.</summary>
internal sealed class SingleFlightPromptHost : IPermissionPromptHost
{
    private int _outstanding;

    public int ShowCount { get; private set; }

    public void Show(PermissionKind kind, int requestId)
    {
        if (Interlocked.Increment(ref _outstanding) != 1)
        {
            throw new InvalidOperationException(
                "A second permission prompt was shown while the first was outstanding: "
                + "a prompting path bypassed PermissionRequestQueue.");
        }

        ShowCount++;
    }

    public void Complete() => Interlocked.Decrement(ref _outstanding);
}
```

This is the highest-value artefact in this document. `PermissionRequestQueue`'s own doc comment states
the invariant ("overlapping prompts would let one answer settle the wrong waiter"). With this fake,
the invariant becomes an assertion, and `MainActivity.RequestPermissionsAndWaitAsync` — the second
path at `MainActivity.cs:526` — fails a test the day a harness exercises both. It also makes the
`A026` architecture rule (`RequestPermissions(` allowed in one file) a *dynamic* guarantee rather
than only a textual one.

The same idea covers other single-owner facts: a `FakeModemFactory` that fails if two modems are live
for one port; a `RecordingLogger` assertion that a transition is logged once, not three times
(`C2-015`).

### P4 — The round-trip matrix

For a persisted closed set, iterate the set itself, so a new member cannot be added without a test.

```csharp
[Fact]
public void EveryPortType_RoundTripsThroughItsRecord()
{
    foreach (PortType type in Enum.GetValues<PortType>())
    {
        PortConfig original = PortConfigFactory.Create(type);
        PortRecord record = PortRecordMapper.ToRecord(original);
        IPortTypeSettings? restored = PortRecordMapper.ToTypeSettings(record, logger: null);

        Assert.NotNull(restored);
        Assert.Equal(original.TypeSettings.GetType(), restored.GetType());
        Assert.Equal(type, PortRecordMapper.ToPortType(record));   // and back
    }
}

[Fact]
public void EveryPersistedEnum_HasAnExplicitValue()
{
    Assert.Equal(1, (int)PortType.AprsIs);
    Assert.Equal(2, (int)PortType.Kiss);
    Assert.Equal(3, (int)PortType.Afsk);
}
```

Two properties make this different from the existing mapper tests: it **enumerates** rather than
listing, so a fourth port type is a failing test with no test edit; and it asserts the **numeric**
mapping, which is the only thing that protects an existing database from a reorder.

### P5 — The composition walk

Construct the real container and resolve every registered service. This extends what `ValidateOnBuild`
already does to the things it cannot see: that a service resolves *and is usable*, and that the
startup sequence's declared steps all exist.

```csharp
[Fact]
public void EveryRegisteredServiceResolvesAndIsDisposableSafe()
{
    using ServiceProvider provider = ServiceProviderFactory.Create(TestConfig());

    foreach (ServiceDescriptor descriptor in provider.GetServices<object>() /* or the descriptor list */)
    {
        // resolve once; dispose in reverse order; assert no throw
    }
}
```

Worth building because the codebase has 99 singletons and no scopes: `ValidateScopes` cannot fire
(see `docs/audits/ui-and-async-review.md` §2.1), so composition correctness rests on
`ValidateOnBuild` plus convention.

---

## 4. The seam register

Each seam gets one file under `AetherAprs.Tests/Seams/`, named `*SeamTests.cs`, with the invariant in
the type's doc comment. That naming is the point: a reader can see at a glance which invariants the
project actually defends.

| # | Seam | File | Invariant | Pattern | Closes |
|---|---|---|---|---|---|
| 1 | Port liveness | `PortSessionSeamTests.cs` | coordinator and manager never disagree about whether a port is live | P1 + P2 | `C2-001`…`C2-004` |
| 2 | Port lifecycle under cancellation | `PortCancellationSeamTests.cs` | stopping during connect leaves both owners stopped; no orphaned transport | P1 + P2 | `C2-005`, `C2-008` |
| 3 | Permission prompting | `PermissionSeamTests.cs` | one prompt outstanding at a time; one classification; one report | P3 + P2 | `C2-010`…`C2-014` |
| 4 | Keep-alive | `KeepAliveSeamTests.cs` | one state owner; exactly one telemetry event per transition | P1 + `RecordingLogger` | `C2-015`, `C2-016` |
| 5 | Port type persistence | `PortTypeSeamTests.cs` | every port type survives a write/read round trip and keeps its numeric value | P4 | `C2-018`, `C2-019`, `T2-001` |
| 6 | Packet kind persistence | `PacketKindSeamTests.cs` | every packet kind survives a round trip; a row without its owned record is reported, not silently `Unknown` | P4 | `C2-020`, `C2-021` |
| 7 | Callsign identity | `CallsignIdentitySeamTests.cs` | "is this for me" and "is this the same message" use the same comparer and the same SSID policy | P2 over address pairs | `C2-022` |
| 8 | Delivery state | `MessageDeliverySeamTests.cs` | the store's SQL predicate and `MessageDelivery.IsOpen` agree for every state | P4 over `MessageDelivery` members | `C2-023`…`C2-026` |
| 9 | Settings shape | `SettingsShapeSeamTests.cs` | every settings property survives save → load | P4 over the settings record | `C2-029`, `C2-030` |
| 10 | Wiring | `CompositionSeamTests.cs` | every registered service resolves and disposes | P5 | §2.1 |

Ten files, roughly 60–80 tests. That is a 2 % increase in test count for the class of defect that
has actually reached a device.

### The tests worth writing first

If only three are written, these three:

| Test | Why | Effort |
|---|---|---|
| `TransportFault_CoordinatorAndManagerAgreeThePortIsDown` | reproduces the live bug; fails today | ~40 lines, harness exists |
| `ConcurrentPermissionRequests_NeverOverlapInTheHost` | makes the two-path class impossible | ~60 lines, needs the fake host |
| `EveryPortType_RoundTripsThroughItsRecord` | makes a fourth port type a failing test instead of a `null` row | ~30 lines |

The first one **must fail before the fix**. Write it, watch it fail, then fix `C2-001`, then watch it
pass. That sequence is the proof the fix addressed the defect and not a symptom of it.

---

## 5. Making the seam tests honest

A seam test is worthless if it passes for the wrong reason. Four disciplines:

**5.1 Mutation check.** After writing a seam test, temporarily revert the fix and confirm the test
fails. Record in the commit message which test failed and how. A seam test that cannot fail is
decoration.

**5.2 Never substitute the owner under test.** In `PortSessionSeamTests`, `IPortSessionManager` is
real. If it is substituted, the test is back to the altitude it was meant to leave — this is exactly
how `PortServiceTransportFaultTests` ended up proving attribution only.

**5.3 No wall-clock waits.** `TestClock` exists and `SessionCoordinator` already takes a
`TimeProvider`. A seam test that `await Task.Delay(...)` is a seam test that will flake in CI. Advance
the clock; wait on a `TaskCompletionSource` with `TestTimeouts.TestTimeout`, never on elapsed time.

**5.4 One invariant per file.** When a seam test starts asserting four unrelated things it stops being
reviewable, and a failure stops naming a concept.

---

## 6. What must not be done

- **Do not raise the unit-test count to fix this.** More owner tests cannot detect owner disagreement;
  the count is not the metric.
- **Do not substitute both owners and assert the interaction.** That tests your substitutes.
- **Do not put seam tests in the fast unit loop.** They build a real database and a real container.
  Keep them in the same project but identifiable by the `Seams` folder, so CI can run them
  separately from the 3431 unit tests if the suite grows.
- **Do not add a seam test for a seam that does not exist yet.** Pattern first, seam second: writing
  `PortSessionSeamTests` before `C2-001` is fixed is correct; writing `IcomSeamTests` for the future
  ICOM port type is the speculative-generality smell this whole exercise is removing.

---

## 7. How this pairs with the architecture rules

The two halves defend different moments.

```mermaid
graph LR
    A["Developer writes a second path"] --> B{"Architecture rule"}
    B -->|"A026: RequestPermissions(<br/>only in ActivityPromptHost"| C["fails at build"]
    A --> D{"Seam test"}
    D -->|"SingleFlightPromptHost<br/>throws on overlap"| E["fails at test"]
    C --> F["the second owner<br/>is never written"]
    E --> F
    G["Existing second owner"] --> D
    G --> H["rule + test both fail<br/>until it is deleted"]
```

- The **rule** (`A020`–`A026` in the architectural review's §11) stops a second owner being *written*.
  It is cheap, deterministic, and works on a symbol.
- The **seam test** stops a second owner *behaving*. It works on facts, and it catches the case no
  rule can express — two components that are each individually correct.

`A026` (`RequestPermissions(` in one file) plus the single-flight fake together make the permission
seam a compile-and-test error rather than a review comment. That combination is the answer to "can we
catch more than class bugs".

---

## 8. Adoption sequence

| Step | Work | Outcome |
|---|---|---|
| 1 | Add `AetherAprs.Tests/Seams/` with `PortSessionSeamTests` + `AssertAgreement` | reproduces `C2-001`; fails |
| 2 | Fix `C2-001` (detach on fault, facts drive the state machine) | seam test passes |
| 3 | Add `PermissionSeamTests` + `SingleFlightPromptHost`, then `A026` | the Bluetooth class cannot return |
| 4 | Add `PortTypeSeamTests` + the numeric mapping assertions, then the `PortType` enum | a fourth port type is a failing test |
| 5 | Add the remaining register entries as their slices land | ten invariants, each named |

Steps 1–2 and 3–4 are independent and can run in either order. Steps 5 is deliberately incremental:
a seam test is written in the slice that touches its seam, so it describes the code that replaces
the old code, not the code being removed.
