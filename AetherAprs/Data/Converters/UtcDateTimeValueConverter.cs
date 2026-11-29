// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AetherAprs.Data.Converters;

/// <summary>
/// Preserves the UTC contract for DateTime values stored by SQLite.
/// </summary>
public sealed class UtcDateTimeValueConverter : ValueConverter<DateTime, DateTime>
{
    public UtcDateTimeValueConverter()
        : base(
            value => ToUtc(value),
            value => DateTime.SpecifyKind(value, DateTimeKind.Utc))
    {
    }

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        // A local wall-clock instant would be silently reinterpreted as UTC by
        // ToUniversalTime, hiding a caller that forgot to convert. Refuse it instead.
        DateTimeKind.Local => throw new ArgumentException(
            "Persisted timestamps must be UTC; use DateTime.UtcNow or convert the value explicitly.",
            nameof(value)),
        // Unspecified is the shape EF's provider and the tests use for a UTC value;
        // it is stored as-is and read back with Kind=Utc.
        _ => value
    };
}
