// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Models.Quantities;

/// <summary>
/// A symbol rate in bits per second: a positive whole number of symbols per
/// second. The unit is part of the type, so a baud rate cannot be passed where a
/// frequency is expected.
/// </summary>
public readonly record struct BaudRate
{
    private BaudRate(int value) => Value = value;

    /// <summary>Gets the symbol rate in baud.</summary>
    public int Value { get; }

    /// <summary>
    /// Tries to name a symbol rate.
    /// </summary>
    /// <param name="value">The symbol rate in baud; positive.</param>
    /// <param name="baudRate">The symbol rate when the value is valid.</param>
    /// <returns>True when the value names a symbol rate.</returns>
    public static bool TryCreate(int value, out BaudRate baudRate)
    {
        baudRate = default;
        if (value <= 0)
        {
            return false;
        }

        baudRate = new BaudRate(value);
        return true;
    }

    /// <summary>Creates a symbol rate, or throws when the value cannot name one.</summary>
    /// <param name="value">The symbol rate in baud; positive.</param>
    /// <returns>The symbol rate.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="value"/> is not positive.
    /// </exception>
    public static BaudRate From(int value) => TryCreate(value, out BaudRate baudRate)
        ? baudRate
        : throw new ArgumentOutOfRangeException(
            nameof(value), value, "A symbol rate must be positive.");
}
