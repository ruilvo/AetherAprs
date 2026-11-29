// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Resources;

namespace AetherAprs.Localization;

public static class Strings
{
    public static ResourceManager ResourceManager { get; } =
        new("AetherAprs.Localization.Strings", typeof(Strings).Assembly);

    public static string Get(string name, CultureInfo? culture = null) => ResourceManager.GetString(name, culture ?? CultureInfo.CurrentUICulture) ?? name;

    public static string Format(string name, params object?[] args) => string.Format(CultureInfo.CurrentUICulture, Get(name), args);

    // Validation error messages - static properties for DataAnnotations
    public static string ValidationCallsignRequired => Get(nameof(ValidationCallsignRequired));
    public static string ValidationCallsignFormat => Get(nameof(ValidationCallsignFormat));
    public static string ValidationSsidRange => Get(nameof(ValidationSsidRange));
    public static string ValidationDisplayHoursRange => Get(nameof(ValidationDisplayHoursRange));
    public static string ValidationMaxRetriesRange => Get(nameof(ValidationMaxRetriesRange));
    public static string ValidationRetryTimeoutRange => Get(nameof(ValidationRetryTimeoutRange));
    public static string ValidationExpiryMinutesRange => Get(nameof(ValidationExpiryMinutesRange));
    public static string ValidationCommentMaxLength => Get(nameof(ValidationCommentMaxLength));
    public static string ValidationMapFilePath => Get(nameof(ValidationMapFilePath));
    public static string ValidationDigipeaterPathFormat => Get(nameof(ValidationDigipeaterPathFormat));
    public static string ValidationAprsIsToRfAllowlistFormat => Get(nameof(ValidationAprsIsToRfAllowlistFormat));
    public static string ValidationRetentionDaysRange => Get(nameof(ValidationRetentionDaysRange));
    public static string ValidationRetentionRowsRange => Get(nameof(ValidationRetentionRowsRange));
}
