// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Android.Services.Transports;
using AetherAprs.Transports.Kiss;

using Xunit;

namespace AetherAprs.Tests.Android;

/// <summary>
/// Both Bluetooth connectors used to carry their own copy of the connect preamble;
/// these tests pin the behaviour of the single copy they now share: what is reported
/// before each platform call, and which stage a failure is attributed to.
/// </summary>
public sealed class BluetoothKissPreambleTests
{
    private const string ValidAddress = "aa:bb:cc:dd:ee:ff";
    private const string CanonicalAddress = "AA:BB:CC:DD:EE:FF";

    [Fact]
    public async Task PrepareAsync_ReportsEveryStageInOrder_AndReturnsTheResolvedDevice()
    {
        RecordingObserver observer = new();
        FakeAdapter adapter = new();
        FakeDevice device = new("AA:BB:CC:DD:EE:FF");

        BluetoothKissPrepared<FakeAdapter, FakeDevice> prepared = await PrepareAsync(
            observer,
            address: ValidAddress,
            getAdapter: () => adapter,
            getRemoteDevice: (_, address) => address == CanonicalAddress ? device : null);

        Assert.Same(adapter, prepared.Adapter);
        Assert.Same(device, prepared.Device);
        Assert.Equal(
            new[]
            {
                KissConnectionStage.PreparingTransport,
                KissConnectionStage.RequestingPermission,
                KissConnectionStage.ResolvingDevice
            },
            observer.Stages);
        Assert.DoesNotContain(observer.Reports, report => report.Outcome != KissConnectionOutcome.InProgress);
    }

    [Fact]
    public async Task PrepareAsync_NormalizesTheCaseBeforeItReachesTheStack()
    {
        RecordingObserver observer = new();
        string? seenAddress = null;

        await PrepareAsync(
            observer,
            address: ValidAddress,
            getRemoteDevice: (_, address) =>
            {
                seenAddress = address;
                return new FakeDevice(address);
            });

        Assert.Equal(CanonicalAddress, seenAddress);
    }

    [Fact]
    public async Task PrepareAsync_WithoutAnAddress_FailsBeforeAnyPlatformCall()
    {
        RecordingObserver observer = new();
        int permissionCalls = 0;
        int adapterCalls = 0;

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() => PrepareAsync(
            observer,
            address: "   ",
            ensurePermissionAsync: _ =>
            {
                permissionCalls++;
                return Task.CompletedTask;
            },
            getAdapter: () =>
            {
                adapterCalls++;
                return new FakeAdapter();
            }));

        Assert.Equal("settings", exception.ParamName);
        Assert.Contains("Bluetooth LE device address is required.", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, permissionCalls);
        Assert.Equal(0, adapterCalls);
        Assert.Equal(2, observer.Reports.Count);
        Assert.All(observer.Reports, report => Assert.Equal(KissConnectionStage.PreparingTransport, report.Stage));
        Assert.True(observer.Latest?.IsFailure);
    }

    [Fact]
    public async Task PrepareAsync_WithAMalformedAddress_RejectsItBeforeRequestingPermission()
    {
        RecordingObserver observer = new();
        int permissionCalls = 0;

        await Assert.ThrowsAsync<ArgumentException>(() => PrepareAsync(
            observer,
            address: "AA:BB:CC:DD:EE",
            ensurePermissionAsync: _ =>
            {
                permissionCalls++;
                return Task.CompletedTask;
            }));

        Assert.Equal(0, permissionCalls);
        Assert.DoesNotContain(observer.Reports, report => report.Stage == KissConnectionStage.RequestingPermission);
    }

    [Fact]
    public async Task PrepareAsync_WhenThePermissionIsRefused_FailsAtRequestingPermission()
    {
        RecordingObserver observer = new();
        int adapterCalls = 0;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PrepareAsync(
            observer,
            ensurePermissionAsync: _ => throw new UnauthorizedAccessException("Bluetooth permissions were not granted."),
            getAdapter: () =>
            {
                adapterCalls++;
                return new FakeAdapter();
            }));

        Assert.Equal(0, adapterCalls);
        Assert.Equal(KissConnectionStage.RequestingPermission, observer.Latest?.Stage);
        Assert.True(observer.Latest?.IsFailure);
        Assert.Equal("Bluetooth permissions were not granted.", observer.Latest?.Failure);
    }

    [Fact]
    public async Task PrepareAsync_WhenThePermissionWaitIsCancelled_ReportsCancellationAtThePrompt()
    {
        RecordingObserver observer = new();
        using CancellationTokenSource cancellation = new();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PrepareAsync(
            observer,
            ensurePermissionAsync: token =>
            {
                cancellation.Cancel();
                return Task.FromCanceled(token);
            },
            cancellationToken: cancellation.Token));

        Assert.Equal(KissConnectionStage.RequestingPermission, observer.Latest?.Stage);
        Assert.Equal(KissConnectionOutcome.Cancelled, observer.Latest?.Outcome);
    }

    [Fact]
    public async Task PrepareAsync_WhenBluetoothIsOff_FailsAtResolvingTheDevice()
    {
        RecordingObserver observer = new();
        int deviceCalls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(
            observer,
            getAdapter: () => new FakeAdapter { Enabled = false },
            getRemoteDevice: (_, address) =>
            {
                deviceCalls++;
                return new FakeDevice(address);
            }));

        Assert.Equal(0, deviceCalls);
        Assert.Equal(KissConnectionStage.ResolvingDevice, observer.Latest?.Stage);
        Assert.Equal("Bluetooth is disabled.", observer.Latest?.Failure);
    }

    [Fact]
    public async Task PrepareAsync_WhenTheDeviceIsUnknown_NamesTheLabelAndTheAddress()
    {
        RecordingObserver observer = new();

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(
            observer,
            deviceLabel: "Bluetooth Classic",
            getRemoteDevice: (_, _) => null));

        Assert.Contains("Bluetooth Classic device 'AA:BB:CC:DD:EE:FF' was not found.", exception.Message, StringComparison.Ordinal);
        Assert.Equal(KissConnectionStage.ResolvingDevice, observer.Latest?.Stage);
    }

    [Fact]
    public async Task PrepareAsync_WhenTheAdapterIsUnavailable_KeepsTheAdapterMessage()
    {
        RecordingObserver observer = new();

        await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(
            observer,
            getAdapter: () => throw new InvalidOperationException("Bluetooth adapter is not available on this device.")));

        Assert.Equal(KissConnectionStage.ResolvingDevice, observer.Latest?.Stage);
        Assert.Equal("Bluetooth adapter is not available on this device.", observer.Latest?.Failure);
    }

    [Fact]
    public async Task PrepareAsync_SuccessReportsNoTerminalOutcome()
    {
        RecordingObserver observer = new();

        await PrepareAsync(observer);

        Assert.All(observer.Reports, report => Assert.False(report.IsTerminal));
    }

    private static Task<BluetoothKissPrepared<FakeAdapter, FakeDevice>> PrepareAsync(
        RecordingObserver observer,
        string? address = ValidAddress,
        string deviceLabel = "Bluetooth LE",
        Func<CancellationToken, Task>? ensurePermissionAsync = null,
        Func<FakeAdapter>? getAdapter = null,
        Func<FakeAdapter, string, FakeDevice?>? getRemoteDevice = null,
        CancellationToken? cancellationToken = null) =>
        BluetoothKissPreamble.PrepareAsync(
            new BluetoothKissTarget(
                KissTransportKind.BluetoothLe,
                deviceLabel,
                address,
                "settings"),
            new KissConnectionContext(observer, 1),
            ensurePermissionAsync ?? (_ => Task.CompletedTask),
            getAdapter ?? (() => new FakeAdapter()),
            adapter => adapter.Enabled,
            getRemoteDevice ?? ((_, resolved) => new FakeDevice(resolved)),
            cancellationToken ?? TestContext.Current.CancellationToken);

    private sealed class FakeAdapter
    {
        public bool Enabled { get; init; } = true;
    }

    private sealed class FakeDevice(string address)
    {
        public string Address { get; } = address;
    }

    private sealed class RecordingObserver : IKissConnectionObserver
    {
        public List<KissConnectionProgress> Reports { get; } = [];

        public KissConnectionProgress? Latest => Reports.Count > 0 ? Reports[^1] : null;

        public IReadOnlyList<KissConnectionStage> Stages
        {
            get
            {
                List<KissConnectionStage> stages = [];
                foreach (KissConnectionProgress report in Reports)
                {
                    stages.Add(report.Stage);
                }

                return stages;
            }
        }

        public void Report(KissConnectionProgress progress) => Reports.Add(progress);
    }
}
