// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Android.Services.Transports;
using AetherAprs.Services.Platform;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Seams;

/// <summary>
/// Invariant: every permission kind is prompted through the one queue, so a
/// second prompt can never be shown while the first is outstanding.
/// </summary>
public sealed class PermissionSeamTests
{
    // BatteryOptimization is a settings intent, not a runtime prompt, so it has
    // no queue path to exercise. PermissionKindTests pins its empty request shape.
    [Theory]
    [InlineData(PermissionKind.Notifications)]
    [InlineData(PermissionKind.Bluetooth)]
    [InlineData(PermissionKind.Location)]
    [InlineData(PermissionKind.BackgroundLocation)]
    [InlineData(PermissionKind.Audio)]
    public async Task EveryPromptPath_GoesThroughTheQueue(PermissionKind kind)
    {
        SingleFlightPromptHost host = new();
        using PermissionRequestQueue queue = new(host);
        IPermissionService permissions = new QueueBackedPermissionService(queue);

        Task<PermissionRequestResult> request = permissions.RequestAsync(
            kind,
            TestContext.Current.CancellationToken);

        (PermissionKind shown, int requestId) = await host.NextShownAsync();
        Assert.Equal(kind, shown);
        Assert.Equal(1, host.ShowCount);
        Assert.Null(host.Violation);

        // The prompt is answered before the queue is told, so the next request may
        // show its prompt as soon as the queue releases its gate.
        host.Complete();
        Assert.True(queue.Complete(requestId, granted: true));

        PermissionRequestResult result = await request;
        Assert.Equal(PermissionOutcome.Granted, result.Outcome);
        Assert.Equal(kind, result.Kind);
    }

    [Fact]
    public async Task ConcurrentRequests_NeverOverlapInTheHost()
    {
        SingleFlightPromptHost host = new();
        using PermissionRequestQueue queue = new(host);
        IPermissionService permissions = new QueueBackedPermissionService(queue);
        PermissionKind[] kinds =
        [
            PermissionKind.Notifications,
            PermissionKind.Bluetooth,
            PermissionKind.Location,
            PermissionKind.BackgroundLocation,
            PermissionKind.Audio,
        ];

        Task<PermissionRequestResult>[] requests = new Task<PermissionRequestResult>[kinds.Length];
        for (int index = 0; index < kinds.Length; index++)
        {
            requests[index] = permissions.RequestAsync(
                kinds[index],
                TestContext.Current.CancellationToken);
        }

        for (int index = 0; index < kinds.Length; index++)
        {
            (_, int requestId) = await host.NextShownAsync();
            Assert.Null(host.Violation);

            host.Complete();
            Assert.True(queue.Complete(requestId, granted: true));
        }

        PermissionRequestResult[] results = await Task.WhenAll(requests);
        Assert.All(results, result => Assert.Equal(PermissionOutcome.Granted, result.Outcome));
        Assert.Null(host.Violation);
        Assert.Equal(kinds.Length, host.ShowCount);
    }

    [Theory]
    [InlineData(PermissionKind.Notifications)]
    [InlineData(PermissionKind.Bluetooth)]
    [InlineData(PermissionKind.Location)]
    [InlineData(PermissionKind.BackgroundLocation)]
    [InlineData(PermissionKind.Audio)]
    public void Read_FoldsEveryKindByItsSatisfactionRule(PermissionKind kind)
    {
        // AndroidPermissionService.Read builds this array from the table and folds
        // it with the kind's satisfaction rule; one denial still reads as granted
        // only when the rule is Any, as it is for fine-or-coarse location.
        (string[] permissions, PermissionSatisfaction satisfaction) =
            PermissionKindMapping.GetRequestShape(kind);

        bool[] grants = new bool[permissions.Length];
        Array.Fill(grants, true);
        Assert.True(PermissionKindMapping.IsSatisfied(satisfaction, grants));

        if (permissions.Length < 2)
        {
            return;
        }

        grants[^1] = false;
        Assert.Equal(
            satisfaction is PermissionSatisfaction.Any,
            PermissionKindMapping.IsSatisfied(satisfaction, grants));
    }

    [Fact]
    public async Task BluetoothConnector_Denied_ReportsOnceAndThrows()
    {
        IPermissionService permissions = Substitute.For<IPermissionService>();
        permissions.RequestAsync(PermissionKind.Bluetooth, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(PermissionRequestResult.Denied(PermissionKind.Bluetooth)));
        IPermissionAttentionReporter attention = Substitute.For<IPermissionAttentionReporter>();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            BluetoothAccessRequest.EnsureAsync(
                permissions,
                attention,
                TestContext.Current.CancellationToken));

        await permissions.Received(1).RequestAsync(
            PermissionKind.Bluetooth,
            Arg.Any<CancellationToken>());
        attention.Received(1).Report(Arg.Is<PermissionRequestResult>(result =>
            result.Kind == PermissionKind.Bluetooth &&
            result.Outcome == PermissionOutcome.Denied));
    }

    [Fact]
    public async Task BluetoothConnector_Granted_DoesNotPrompt()
    {
        IPermissionService permissions = Substitute.For<IPermissionService>();
        permissions.RequestAsync(PermissionKind.Bluetooth, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(PermissionRequestResult.Granted(PermissionKind.Bluetooth)));
        IPermissionAttentionReporter attention = Substitute.For<IPermissionAttentionReporter>();

        await BluetoothAccessRequest.EnsureAsync(
            permissions,
            attention,
            TestContext.Current.CancellationToken);

        // The gateway owns the prompt; the connector asks it once and never calls a
        // prompt path of its own.
        await permissions.Received(1).RequestAsync(
            PermissionKind.Bluetooth,
            Arg.Any<CancellationToken>());
        attention.Received(1).Report(Arg.Is<PermissionRequestResult>(result =>
            result.Kind == PermissionKind.Bluetooth &&
            result.Outcome == PermissionOutcome.Granted));
    }

    /// <summary>
    /// The test's gateway: it delegates every kind to the same production queue,
    /// which is the only place allowed to call the prompt host.
    /// </summary>
    private sealed class QueueBackedPermissionService(PermissionRequestQueue queue) : IPermissionService
    {
        /// <inheritdoc/>
        public async Task<PermissionRequestResult> RequestAsync(
            PermissionKind kind,
            CancellationToken cancellationToken = default)
        {
            PermissionPromptResult prompt = await queue
                .RequestAsync(kind, cancellationToken)
                .ConfigureAwait(false);

            return prompt switch
            {
                PermissionPromptResult.Granted => PermissionRequestResult.Granted(kind),
                PermissionPromptResult.Denied => PermissionRequestResult.Denied(kind),
                PermissionPromptResult.Abandoned => PermissionRequestResult.Unavailable(kind),
                _ => throw new InvalidOperationException(
                    $"The prompt result {prompt} is unknown."),
            };
        }

        /// <inheritdoc/>
        public PermissionGrant Read(PermissionKind kind) => PermissionGrant.Granted;

        /// <inheritdoc/>
        public Task<bool> OpenApplicationSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}
