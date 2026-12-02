// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Models.Quantities;

/// <summary>
/// A frequency in hertz: a finite, non-negative value. The unit is part of the
/// type, so a frequency cannot be passed where a baud rate or a sample rate is
/// expected.
/// </summary>
public readonly record struct Hertz
{
    /// <summary>The zero frequency, used where a tone or an offset is absent.</summary>
    public static readonly Hertz Zero = new(0.0);

    private Hertz(double value) => Value = value;

    /// <summary>Gets the frequency in hertz.</summary>
    public double Value { get; }

    /// <summary>
    /// Tries to name a frequency.
    /// </summary>
    /// <param name="value">The frequency in hertz; finite and non-negative.</param>
    /// <param name="hertz">The frequency when the value is valid.</param>
    /// <returns>True when the value names a frequency.</returns>
    public static bool TryCreate(double value, out Hertz hertz)
    {
        hertz = default;
        if (!double.IsFinite(value) || value < 0.0)
        {
            return false;
        }

        hertz = new Hertz(value);
        return true;
    }

    /// <summary>Creates a frequency, or throws when the value cannot name one.</summary>
    /// <param name="value">The frequency in hertz; finite and non-negative.</param>
    /// <returns>The frequency.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="value"/> is not finite or is negative.
    /// </exception>
    public static Hertz From(double value) => TryCreate(value, out Hertz hertz)
        ? hertz
        : throw new ArgumentOutOfRangeException(
            nameof(value), value, "A frequency must be finite and non-negative.");
}
