// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Services.Platform;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Startup;

/// <summary>
/// Decides which runtime permissions the enabled ports need and asks for exactly
/// those, so a launch that runs no port never prompts the operator.
/// </summary>
/// <remarks>
/// Which permission a port needs is <see cref="PortPermissions.GetRequiredPermissions"/>'s
/// question, not this type's: the startup burst only unions the answer across the
/// enabled ports, so a new transport or modulation is described in one place and
/// both the launch and the enable-a-port-later prompt see it.
/// </remarks>
internal static class PortStartupPermissions
{
    /// <summary>
    /// Requests the permissions the enabled ports need.
    /// </summary>
    /// <param name="ports">Every configured port; disabled ports are ignored.</param>
    /// <param name="permissions">The platform permission adapter.</param>
    /// <param name="logger">The logger for denied permissions.</param>
    /// <param name="cancellationToken">Cancels between prompts.</param>
    /// <param name="attention">
    /// Collects the outcomes that still need the operator, so a page can show them
    /// and offer the settings shortcut.
    /// </param>
    public static async Task RequestAsync(
        IReadOnlyList<PortConfig> ports,
        IPermissionService permissions,
        ILogger logger,
        CancellationToken cancellationToken,
        IPermissionAttentionReporter? attention = null)
    {
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(logger);

        List<PermissionKind> kinds = [.. ports
            .Where(port => port.IsEnabled)
            .SelectMany(PortPermissions.GetRequiredPermissions)
            .Distinct()];

        if (kinds.Count == 0)
        {
            logger.LogInformation("No port is enabled, so startup requests no port runtime permission.");
            return;
        }

        // Order the prompts so the one the operator most likely understands first
        // is also the one the foreground service needs, regardless of port order.
        kinds.Sort((left, right) => RequestOrder(left).CompareTo(RequestOrder(right)));

        await PortPermissions
            .RequestAsync(kinds, permissions, logger, cancellationToken, attention)
            .ConfigureAwait(false);
    }

    private static int RequestOrder(PermissionKind kind) => kind switch
    {
        PermissionKind.Notifications => 0,
        PermissionKind.Bluetooth => 1,
        PermissionKind.Audio => 2,
        _ => 3
    };
}
