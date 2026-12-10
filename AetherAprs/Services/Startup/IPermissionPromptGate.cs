// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.Services.Startup;

/// <summary>
/// Decides when the launch permission burst may ask the operator.
/// </summary>
/// <remarks>
/// <para>
/// The burst cannot prompt from the moment startup runs. A platform that answers
/// permission requests through its foreground window needs that window to host the
/// dialog, and startup begins before the window exists: the sequence is started while
/// the application is still being created, and its first steps read the database and
/// the settings. Every kind used to be reported as unavailable on a cold start for
/// exactly that reason, with no dialog ever shown.
/// </para>
/// <para>
/// The gate is therefore a one-way signal. Startup finishes its non-interactive work
/// first, and the platform - or the composition root on a host with no window - opens
/// the gate when an operator can actually be shown a dialog. Opening it again is
/// harmless, so a re-created activity may open it from every callback that proves it
/// can host a dialog.
/// </para>
/// </remarks>
public interface IPermissionPromptGate
{
    /// <summary>
    /// Waits until the launch burst may ask the operator.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes once the gate is open.</returns>
    Task WaitAsync(CancellationToken cancellationToken = default);
}
