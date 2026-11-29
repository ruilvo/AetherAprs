// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

using AetherAprs.Configuration.Settings;

namespace AetherAprs.ViewModels.Pages;

/// <summary>
/// The hint each numeric settings field shows while it is empty.
/// </summary>
/// <remarks>
/// The hints are read from the settings record, so a hint cannot advertise a value the
/// application would not use. That is how the retry field came to offer 5 while the
/// stored default was 3.
/// </remarks>
public sealed class SettingsHints
{
    private static readonly AprsSettings Defaults = new();

    /// <summary>Gets the hint for the custom display window.</summary>
    public string CustomDisplayTimeRangeHours { get; } = Format(Defaults.CustomDisplayTimeRangeHours);

    /// <summary>Gets the hint for the packet retention window.</summary>
    public string PacketRetentionDays { get; } = Format(Defaults.PacketRetentionDays);

    /// <summary>Gets the hint for the retained row bound.</summary>
    public string PacketRetentionMaxRows { get; } = Format(Defaults.PacketRetentionMaxRows);

    /// <summary>Gets the hint for the message retry count.</summary>
    public string MessageMaxRetries { get; } = Format(Defaults.MessageMaxRetries);

    /// <summary>Gets the hint for the message retry timeout.</summary>
    public string MessageRetryTimeoutSeconds { get; } = Format(Defaults.MessageRetryTimeoutSeconds);

    /// <summary>Gets the hint for the message expiry window.</summary>
    public string MessageExpiryMinutes { get; } = Format(Defaults.MessageExpiryMinutes);

    private static string Format(int value) => value.ToString(CultureInfo.CurrentCulture);
}
