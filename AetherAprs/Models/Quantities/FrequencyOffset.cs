// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Models.Quantities;

/// <summary>
/// A shift between two frequencies in hertz: finite and signed, because a signal can sit
/// either side of the frequency it was expected at. <see cref="Hertz"/> names an absolute
/// frequency and is therefore non-negative; the difference of two of them is this type.
/// The unit is part of the type, so a shift cannot be passed where a frequency is
/// expected.
/// </summary>
public readonly record struct FrequencyOffset
{
    /// <summary>The zero shift: the signal is where it was expected.</summary>
    public static readonly FrequencyOffset Zero = new(0.0);

    private FrequencyOffset(double value) => Value = value;

    /// <summary>Gets the shift in hertz.</summary>
    public double Value { get; }

    /// <summary>
    /// Tries to name a frequency shift.
    /// </summary>
    /// <param name="value">The shift in hertz; finite, of either sign.</param>
    /// <param name="offset">The shift when the value is valid.</param>
    /// <returns>True when the value names a shift.</returns>
    public static bool TryCreate(double value, out FrequencyOffset offset)
    {
        offset = default;
        if (!double.IsFinite(value))
        {
            return false;
        }

        offset = new FrequencyOffset(value);
        return true;
    }

    /// <summary>Creates a frequency shift, or throws when the value cannot name one.</summary>
    /// <param name="value">The shift in hertz; finite, of either sign.</param>
    /// <returns>The shift.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="value"/> is not finite.
    /// </exception>
    public static FrequencyOffset From(double value) => TryCreate(value, out FrequencyOffset offset)
        ? offset
        : throw new ArgumentOutOfRangeException(
            nameof(value), value, "A frequency shift must be finite.");

    /// <summary>
    /// Whether the shift lies within <c>±<paramref name="bound"/></c>, the range a receiver
    /// can be relied on to pull in.
    /// </summary>
    /// <param name="bound">The largest shift that is still inside the range.</param>
    /// <returns>True when the shift is no wider than the bound.</returns>
    public bool IsWithin(Hertz bound) => Math.Abs(Value) <= bound.Value;
}
