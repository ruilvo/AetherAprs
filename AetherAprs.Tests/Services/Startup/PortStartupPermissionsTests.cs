// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Startup;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Services.Startup;

public sealed class PortStartupPermissionsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequestAsync_WhenABluetoothTransportIsEnabled_RequestsBluetooth(bool enabled)
    {
        IPermissionService permissions = AllowAll();

        await PortStartupPermissions.RequestAsync(
            [CreateKissPort(enabled, new BluetoothLeKissTransportSettings())],
            permissions,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        await permissions.Received(enabled ? 1 : 0)
            .RequestAsync(PermissionKind.Bluetooth, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestAsync_WhenATcpTransportIsEnabled_DoesNotRequestBluetooth()
    {
        IPermissionService permissions = AllowAll();

        await PortStartupPermissions.RequestAsync(
            [CreateKissPort(enabled: true, new TcpKissTransportSettings())],
            permissions,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        await permissions.DidNotReceive().RequestAsync(PermissionKind.Bluetooth, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestAsync_RequestsAudioOnlyForAnEnabledAfskPort()
    {
        IPermissionService permissions = AllowAll();

        await PortStartupPermissions.RequestAsync(
            [CreateAfskPort(enabled: true), CreateKissPort(enabled: true)],
            permissions,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        await permissions.Received(1).RequestAsync(PermissionKind.Audio, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestAsync_WithoutEnabledPorts_RequestsNothing()
    {
        IPermissionService permissions = Substitute.For<IPermissionService>();

        await PortStartupPermissions.RequestAsync(
            [CreateAfskPort(enabled: false), CreateKissPort(enabled: false, new BluetoothLeKissTransportSettings())],
            permissions,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        await permissions.DidNotReceive().RequestAsync(Arg.Any<PermissionKind>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestAsync_RequestsOnlyWhatTheEnabledPortsNeed()
    {
        IPermissionService permissions = AllowAll();
        PortConfig[] ports =
        [
            CreateKissPort(enabled: true, new BluetoothLeKissTransportSettings()),
            CreateAfskPort(enabled: false)
        ];

        await PortStartupPermissions.RequestAsync(
            ports,
            permissions,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        await permissions.Received(1).RequestAsync(PermissionKind.Notifications, Arg.Any<CancellationToken>());
        await permissions.Received(1).RequestAsync(PermissionKind.Bluetooth, Arg.Any<CancellationToken>());
        await permissions.DidNotReceive().RequestAsync(PermissionKind.Audio, Arg.Any<CancellationToken>());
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
        PortConfig[] ports =
        [
            CreateKissPort(enabled: true, new BluetoothClassicKissTransportSettings()),
            CreateAfskPort(enabled: true)
        ];

        await PortStartupPermissions.RequestAsync(
            ports,
            permissions,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        await permissions.Received(1).RequestAsync(PermissionKind.Bluetooth, Arg.Any<CancellationToken>());
        await permissions.Received(1).RequestAsync(PermissionKind.Audio, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestAsync_WhenAPermissionIsBlocked_ReportsItForTheOperator()
    {
        IPermissionService permissions = AllowAll();
        permissions.RequestAsync(PermissionKind.Bluetooth, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(PermissionRequestResult.PermanentlyDenied(PermissionKind.Bluetooth)));
        PermissionAttentionService attention = new();

        await PortStartupPermissions.RequestAsync(
            [CreateKissPort(enabled: true, new BluetoothLeKissTransportSettings())],
            permissions,
            NullLogger.Instance,
            TestContext.Current.CancellationToken,
            attention);

        PermissionAttention reported = Assert.Single(attention.Outstanding);
        Assert.Equal(PermissionKind.Bluetooth, reported.Kind);
        Assert.True(reported.RequiresApplicationSettings);
    }

    private static IPermissionService AllowAll()
    {
        IPermissionService permissions = Substitute.For<IPermissionService>();
        permissions.RequestAsync(Arg.Any<PermissionKind>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(PermissionRequestResult.Granted(call.Arg<PermissionKind>())));
        return permissions;
    }

    private static PortConfig CreateKissPort(
        bool enabled,
        IKissTransportSettings? transport = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = "KISS",
            IsEnabled = enabled,
            TypeSettings = new KissSettings { Transport = transport ?? new TcpKissTransportSettings() }
        };

    private static PortConfig CreateAfskPort(bool enabled) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = "AFSK",
            IsEnabled = enabled,
            TypeSettings = new SoundcardSettings()
        };
}
