// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.ComponentModel.DataAnnotations;

using AetherAprs.Configuration.Settings;

namespace AetherAprs.ViewModels.Validation;

/// <summary>
/// Accepts a comma-separated APRS digipeater path such as <c>WIDE1-1,WIDE2-1</c>.
/// </summary>
/// <remarks>
/// The saved setting is what the packet factory turns into the AX.25 digipeater field
/// at transmit time, and that parser throws on a hop it cannot read. The rule lives in
/// <see cref="SettingsValidation"/> so a field edit and a file binding reject exactly
/// the same input instead of failing the beacon after the operator has moved on.
/// </remarks>
[AttributeUsage(
    AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter,
    AllowMultiple = false)]
public sealed class AprsPathAttribute : ValidationAttribute
{
    /// <summary>Longest accepted path, matching the AX.25 digipeater field limit.</summary>
    public const int MaxHops = SettingsValidation.MaxDigipeaterPathHops;

    /// <inheritdoc />
    public override bool IsValid(object? value)
    {
        if (value is null)
        {
            return true;
        }

        return value is string path && SettingsValidation.IsValidDigipeaterPath(path);
    }
}
