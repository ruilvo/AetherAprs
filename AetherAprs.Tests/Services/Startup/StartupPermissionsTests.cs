// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Services.Platform;
using AetherAprs.Services.Startup;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Services.Startup;

/// <summary>
/// The launch burst asks for every permission the application can use, whatever is
/// configured, so the operator answers them once instead of meeting them as
/// interruptions later.
/// </summary>
public sealed class StartupPermissionsTests
{
    [Fact]
    public async Task RequestAsync_AsksForEveryPermissionTheApplicationCanUse()
    {
        IPermissionService permissions = AllowAll();
        List<PermissionKind> requested = [];
        permissions.RequestAsync(Arg.Any<PermissionKind>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                requested.Add(call.Arg<PermissionKind>());
                return Task.FromResult(PermissionRequestResult.Granted(call.Arg<PermissionKind>()));
            });

        await StartupPermissions.RequestAsync(
            permissions,
            OpenGate(),
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        // Every member of the enum, so a permission added later is requested without
        // this test having to be updated to know about it.
        Assert.Equal(Enum.GetValues<PermissionKind>().Order(), requested.Order());
    }

    [Fact]
    public async Task RequestAsync_IncludesLocationAndBattery_WhichNoPortRequires()
    {
        IPermissionService permissions = AllowAll();

        await StartupPermissions.RequestAsync(
            permissions,
            OpenGate(),
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        // Location feeds the map on the first frame, and the battery exemption is what
        // keeps tracking alive in the background; neither belongs to a port, and both
        // were silently dropped when the burst was derived from enabled ports.
        await permissions.Received(1).RequestAsync(PermissionKind.Location, Arg.Any<CancellationToken>());
        await permissions.Received(1).RequestAsync(PermissionKind.BatteryOptimization, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestAsync_AsksOncePerKind()
    {
        IPermissionService permissions = AllowAll();

        await StartupPermissions.RequestAsync(
            permissions,
            OpenGate(),
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        // A duplicate would show the operator the same dialog twice.
        Assert.Equal(
            StartupPermissions.AllRequestedKinds.Count,
            StartupPermissions.AllRequestedKinds.Distinct().Count());
        await permissions.Received(1).RequestAsync(PermissionKind.Location, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestAsync_AsksBackgroundLocationAfterForegroundLocation()
    {
        IPermissionService permissions = AllowAll();
        List<PermissionKind> requested = [];
        permissions.RequestAsync(Arg.Any<PermissionKind>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                requested.Add(call.Arg<PermissionKind>());
                return Task.FromResult(PermissionRequestResult.Granted(call.Arg<PermissionKind>()));
            });

        await StartupPermissions.RequestAsync(
            permissions,
            OpenGate(),
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        // Android only offers the "all the time" option once fine location is granted,
        // so asking in the other order shows the operator a settings page that explains
        // nothing.
        Assert.True(
            requested.IndexOf(PermissionKind.Location) < requested.IndexOf(PermissionKind.BackgroundLocation),
            $"Location must be asked before background location, but the order was {string.Join(", ", requested)}.");
    }

    [Theory]
    [InlineData(PermissionOutcome.Denied)]
    [InlineData(PermissionOutcome.PermanentlyDenied)]
    [InlineData(PermissionOutcome.Unavailable)]
    public async Task RequestAsync_AnUnmetPermission_DoesNotSkipTheNextRequest(PermissionOutcome outcome)
    {
        IPermissionService permissions = AllowAll();
        permissions.RequestAsync(PermissionKind.Bluetooth, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PermissionRequestResult(PermissionKind.Bluetooth, outcome)));

        await StartupPermissions.RequestAsync(
            permissions,
            OpenGate(),
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        // A refusal of one permission must not silently drop the rest of the burst.
        await permissions.Received(1).RequestAsync(PermissionKind.Bluetooth, Arg.Any<CancellationToken>());
        await permissions.Received(1).RequestAsync(PermissionKind.Audio, Arg.Any<CancellationToken>());
        await permissions.Received(1).RequestAsync(PermissionKind.Location, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AllRequestedKinds_IsAsTheOperatorIsAsked()
    {
        // Pinned as a sequence, not a set: the order is what makes the operator's
        // experience coherent, and a permission silently moving is a behaviour change.
        Assert.Equal(
            [
                PermissionKind.Notifications,
                PermissionKind.Bluetooth,
                PermissionKind.Audio,
                PermissionKind.Location,
                PermissionKind.BackgroundLocation,
                PermissionKind.BatteryOptimization
            ],
            StartupPermissions.AllRequestedKinds);
    }

    [Fact]
    public async Task RequestAsync_WhenAPermissionIsBlocked_ReportsItForTheOperator()
    {
        IPermissionService permissions = AllowAll();
        permissions.RequestAsync(PermissionKind.Location, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(PermissionRequestResult.PermanentlyDenied(PermissionKind.Location)));
        PermissionAttentionService attention = new();

        await StartupPermissions.RequestAsync(
            permissions,
            OpenGate(),
            NullLogger.Instance,
            TestContext.Current.CancellationToken,
            attention);

        PermissionAttention reported = Assert.Single(
            attention.Outstanding,
            entry => entry.Kind == PermissionKind.Location);
        Assert.True(reported.RequiresApplicationSettings);
    }

    private static IPermissionService AllowAll()
    {
        IPermissionService permissions = Substitute.For<IPermissionService>();
        permissions.RequestAsync(Arg.Any<PermissionKind>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(PermissionRequestResult.Granted(call.Arg<PermissionKind>())));
        return permissions;
    }

    [Fact]
    public async Task RequestAsync_BeforeTheGateOpens_AsksForNothing()
    {
        IPermissionService permissions = AllowAll();
        HostPermissionPromptGate gate = new();

        Task burst = StartupPermissions.RequestAsync(
            permissions,
            gate,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        // The platform answers a prompt through its window, and startup begins before
        // that window exists. Asking any earlier is the bug this gate exists to stop.
        await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        Assert.False(burst.IsCompleted);
        await permissions.DidNotReceiveWithAnyArgs().RequestAsync(
            default,
            TestContext.Current.CancellationToken);

        gate.Open();
        await burst;

        await permissions.Received(1).RequestAsync(PermissionKind.Audio, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void RequestAsync_WhenNoWindowEverOpens_GivesUpInsteadOfHoldingStartup()
    {
        // The budget is the whole contract of the wait: a host that can never show a dialog
        // must still let the steps behind the burst run.
        Assert.True(
            StartupPermissions.WindowWait > TimeSpan.Zero && StartupPermissions.WindowWait <= TimeSpan.FromSeconds(30),
            $"the wait budget is {StartupPermissions.WindowWait}, which either never expires or outlasts startup");
    }

    [Fact]
    public async Task RequestAsync_WhenAKindCouldNotBeAsked_ReportsNothingAndRecordsItAsStillOwed()
    {
        IPermissionService permissions = AllowAll();
        permissions.RequestAsync(PermissionKind.Location, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(PermissionRequestResult.Unavailable(PermissionKind.Location)));
        HostPermissionPromptGate gate = new();
        PermissionAttentionService attention = new();
        gate.Open();

        await StartupPermissions.RequestAsync(
            permissions,
            gate,
            NullLogger.Instance,
            TestContext.Current.CancellationToken,
            attention);

        // An unavailable permission is not an operator answer: the banner must not claim
        // the operator refused something nobody asked, and the burst must not treat the
        // kind as settled either.
        Assert.Empty(attention.Outstanding);
        Assert.Contains(PermissionKind.Location, StartupPermissions.Unasked);
    }

    private static HostPermissionPromptGate OpenGate()
    {
        HostPermissionPromptGate gate = new();
        gate.Open();
        return gate;
    }
}
