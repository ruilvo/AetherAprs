// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.Android.Services.Transports;

/// <summary>
/// Runs a bounded blocking connect and retries it once when the bound expires.
/// Kept free of Android types so the retry rule can be unit-tested.
/// </summary>
/// <remarks>
/// <para>
/// The bound exists because a hung peer can block the native call indefinitely and
/// that call cannot be cancelled. It must therefore be generous enough to cover a
/// slow but successful connect, and a timeout must stay distinguishable from a
/// refusal: the stack reporting an error means the peer answered, so a retry would
/// only repeat the same failure, while a silent timeout means the attempt produced
/// no answer at all.
/// </para>
/// <para>
/// The factory is invoked again for the retry because a timed-out blocking connect
/// leaves the handle unusable; the attempt itself releases the one it opened.
/// </para>
/// </remarks>
internal static class BlockingConnectRetry
{
    /// <summary>How many times one connect is tried when it times out.</summary>
    internal const int DefaultAttempts = 2;

    /// <summary>
    /// Runs <paramref name="connectAsync"/> and retries it while it times out.
    /// </summary>
    /// <param name="connectAsync">
    /// Performs one whole connect attempt and returns its result.
    /// </param>
    /// <param name="attempts">How many attempts to make in total.</param>
    /// <param name="cancellationToken">Cancels between attempts.</param>
    /// <typeparam name="TResult">What a successful attempt produces.</typeparam>
    /// <returns>The result of the attempt that succeeded.</returns>
    /// <exception cref="TimeoutException">Every attempt timed out.</exception>
    public static async Task<TResult> RunAsync<TResult>(
        Func<CancellationToken, Task<TResult>> connectAsync,
        int attempts,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connectAsync);
        ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);

        TimeoutException? lastTimeout = null;

        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                return await connectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException exception)
            {
                // The attempt produced no answer, so another one is allowed. Any
                // other exception means the peer or the stack refused, which a retry
                // would only repeat.
                lastTimeout = exception;
            }
        }

        throw new TimeoutException(
            $"The blocking connect did not complete in {attempts} attempts.",
            lastTimeout);
    }
}
