// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Data.Converters;

using Xunit;

namespace AetherAprs.Tests.Data.Converters;

public sealed class UtcDateTimeValueConverterTests
{
    private static readonly UtcDateTimeValueConverter Converter = new();

    [Fact]
    public void ConvertToProvider_WithALocalValue_Throws()
    {
        DateTime local = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Local);

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => Converter.ConvertToProvider(local));

        Assert.Contains("must be UTC", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertToProvider_WithAUtcValue_PassesItThrough()
    {
        DateTime utc = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);

        Assert.Equal(utc, Converter.ConvertToProvider(utc));
    }

    [Fact]
    public void ConvertToProvider_WithAnUnspecifiedValue_PassesItThrough()
    {
        DateTime unspecified = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Unspecified);

        Assert.Equal(unspecified, Converter.ConvertToProvider(unspecified));
    }

    [Fact]
    public void ConvertFromProvider_ReadsTheStoredValueAsUtc()
    {
        DateTime stored = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Unspecified);

        DateTime read = Assert.IsType<DateTime>(Converter.ConvertFromProvider(stored));

        Assert.Equal(DateTimeKind.Utc, read.Kind);
        Assert.Equal(new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc), read);
    }
}
