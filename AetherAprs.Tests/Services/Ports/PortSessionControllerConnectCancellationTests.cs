// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Services.Ports;
using AetherAprs.Tests.Helpers;
using AetherAprs.Transports.Kiss;

using Xunit;

namespace AetherAprs.Tests.Services.Ports;

/// <summary>
/// Regression tests: the connect path must forward the caller's cancellation token
/// through <see cref="IKissStreamFactory"/> to the Bluetooth connector, so a stuck
/// BLE/RFCOMM connect can be aborted by the supervisor.
/// </summary>
public sealed class PortSessionControllerConnectCancellationTests
{
    [Fact]
    public async Task ConnectAsync_ForwardsCancellationToBluetoothConnectors()
    {
        Guid classicPortId = Guid.NewGuid();
        Guid lePortId = Guid.NewGuid();
        BlockingConnector classicConnector = new(typeof(BluetoothClassicKissTransportSettings));
        BlockingConnector leConnector = new(typeof(BluetoothLeKissTransportSettings));
        KissStreamFactory factory = new([classicConnector, leConnector]);
        using TempAppDatabase db = TempAppDatabase.Create(
            CreatePort(classicPortId, new BluetoothClassicKissTransportSettings
            {
                DeviceAddress = "00:11:22:33:44:55"
            }),
            CreatePort(lePortId, new BluetoothLeKissTransportSettings
            {
                DeviceAddress = "AA:BB:CC:DD:EE:FF"
            }));

        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);
        PortSessionController controller = new(
            configuration,
            TestSessionManager.Create(TestModemFactory.Create(kissStreamFactory: factory)));

        await AssertCancellationIsForwardedAsync(controller, classicPortId, classicConnector);
        await AssertCancellationIsForwardedAsync(controller, lePortId, leConnector);
    }

    [Fact]
    public async Task ConnectAsync_UnknownPort_FailsInsteadOfConnecting()
    {
        using TempAppDatabase db = TempAppDatabase.Create();
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(db);
        await configuration.InitializeAsync(TestContext.Current.CancellationToken);
        PortSessionController controller = new(
            configuration,
            TestSessionManager.Create(TestModemFactory.Create()));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ConnectAsync(
                Guid.NewGuid(),
                attempt: 1,
                TestContext.Current.CancellationToken));
    }

    private static async Task AssertCancellationIsForwardedAsync(
        PortSessionController controller,
        Guid portId,
        BlockingConnector connector)
    {
        using CancellationTokenSource cts = new();
        Task connect = controller.ConnectAsync(portId, attempt: 1, cts.Token);

        await connector.Entered.Task.WaitAsync(
            TestTimeouts.TestTimeout,
            TestContext.Current.CancellationToken).ConfigureAwait(false);
        cts.Cancel();

        // Cancellation must surface to the supervisor as cancellation so it can tell
        // an operator stop from a rejected transport.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => connect.WaitAsync(TestTimeouts.TestTimeout, TestContext.Current.CancellationToken)).ConfigureAwait(false);

        Assert.True(connector.CapturedToken.CanBeCanceled);
        Assert.True(connector.CapturedToken.IsCancellationRequested);
        Assert.True(connector.ObservedCancellation);
    }

    private static PortConfig CreatePort(Guid portId, IKissTransportSettings transport) => new()
    {
        Id = portId,
        Name = $"Bluetooth {portId:N}",
        IsEnabled = false,
        IsRx = true,
        IsTx = true,
        TypeSettings = new KissSettings
        {
            Transport = transport
        }
    };

    private sealed class BlockingConnector(Type settingsType) : IKissStreamConnector
    {
        public Type SettingsType { get; } = settingsType;

        public bool IsSupported => true;

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken CapturedToken { get; private set; }

        public bool ObservedCancellation { get; private set; }

        public async Task<Stream> ConnectAsync(
            IKissTransportSettings settings,
            CancellationToken cancellationToken = default)
        {
            CapturedToken = cancellationToken;
            Entered.TrySetResult();

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                ObservedCancellation = true;
                throw;
            }

            throw new InvalidOperationException("The blocking connect completed unexpectedly.");
        }
    }
}
