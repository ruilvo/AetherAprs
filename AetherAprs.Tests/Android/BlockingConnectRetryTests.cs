// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Android.Services.Transports;

using Xunit;

namespace AetherAprs.Tests.Android;

/// <summary>
/// Regression tests for the Bluetooth Classic connect: a bounded attempt that
/// times out must be retried instead of failing, while a refusal from the stack
/// must fail immediately because a retry would repeat it.
/// </summary>
public sealed class BlockingConnectRetryTests
{
    [Fact]
    public async Task RunAsync_FirstAttemptTimesOut_RetriesAndReturnsTheSecondResult()
    {
        int calls = 0;

        string result = await BlockingConnectRetry.RunAsync(
            _ =>
            {
                calls++;
                return calls == 1
                    ? Task.FromException<string>(new TimeoutException("first attempt gave no answer"))
                    : Task.FromResult("connected");
            },
            BlockingConnectRetry.DefaultAttempts,
            TestContext.Current.CancellationToken);

        Assert.Equal("connected", result);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RunAsync_EveryAttemptTimesOut_ThrowsTimeoutExceptionNamingTheAttempts()
    {
        int calls = 0;

        TimeoutException exception = await Assert.ThrowsAsync<TimeoutException>(() =>
            BlockingConnectRetry.RunAsync<string>(
                _ =>
                {
                    calls++;
                    return Task.FromException<string>(new TimeoutException("no answer"));
                },
                BlockingConnectRetry.DefaultAttempts,
                TestContext.Current.CancellationToken));

        Assert.Equal(BlockingConnectRetry.DefaultAttempts, calls);
        Assert.Contains("2 attempts", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_AttemptIsRefused_FailsWithoutRetrying()
    {
        int calls = 0;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            BlockingConnectRetry.RunAsync<string>(
                _ =>
                {
                    calls++;
                    return Task.FromException<string>(new UnauthorizedAccessException("refused"));
                },
                BlockingConnectRetry.DefaultAttempts,
                TestContext.Current.CancellationToken));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RunAsync_CancelledBeforeRetry_StopsInsteadOfTryingAgain()
    {
        using CancellationTokenSource cancellation = new();
        int calls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BlockingConnectRetry.RunAsync<string>(
                token =>
                {
                    calls++;
                    cancellation.Cancel();
                    return Task.FromException<string>(new TimeoutException("no answer"));
                },
                BlockingConnectRetry.DefaultAttempts,
                cancellation.Token));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RunAsync_SingleAttempt_DoesNotRetry()
    {
        int calls = 0;

        await Assert.ThrowsAsync<TimeoutException>(() =>
            BlockingConnectRetry.RunAsync<string>(
                _ =>
                {
                    calls++;
                    return Task.FromException<string>(new TimeoutException("no answer"));
                },
                1,
                TestContext.Current.CancellationToken));

        Assert.Equal(1, calls);
    }
}
