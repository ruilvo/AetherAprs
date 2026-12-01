// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using Geo;
using Geo.Abstractions.Interfaces;
using Geo.Geodesy;

namespace AetherAprs.Models;

/// <summary>
/// The one place a surface asks for a great-circle distance or a normalized bearing.
/// </summary>
/// <remarks>
/// The map trail, the beacon scheduler, the packet details page and the compass all
/// needed one of these. Each had its own copy: a hand-rolled haversine with a
/// six-decimal-precision earth radius, two identical [0, 360) normalizers, and a
/// [-180, 180] difference used only for a course change. Copies drift, and the two
/// normalizers already disagreed about their output range, so a bearing rendered on
/// one surface could read differently from the same bearing on another.
/// </remarks>
public static class GeoMath
{
    private static readonly IGeodeticCalculator Calculator = new SpheroidCalculator(Spheroid.Wgs84);

    /// <summary>
    /// The great-circle distance between two positions, in meters.
    /// </summary>
    /// <remarks>
    /// Uses the WGS-84 spheroid through <c>Geo</c> rather than a spherical
    /// approximation, so the distance matches the one the beacon scheduler compares
    /// against its minimum-distance setting.
    /// </remarks>
    /// <param name="from">The first position.</param>
    /// <param name="to">The second position.</param>
    /// <returns>The distance in meters, or 0 when the two positions coincide.</returns>
    public static double DistanceMeters(Coordinate from, Coordinate to)
    {
        GeodeticLine? line = Calculator.CalculateOrthodromicLine(from, to);
        return line is null ? 0 : line.Distance.SiValue;
    }

    /// <summary>
    /// Normalizes a bearing to <c>[0, 360)</c>.
    /// </summary>
    /// <param name="degrees">An angle in degrees, of any magnitude and sign.</param>
    /// <returns>The equivalent bearing, at or above 0 and below 360.</returns>
    public static double NormalizeBearing(double degrees)
    {
        double result = degrees % 360.0;
        return result < 0 ? result + 360.0 : result;
    }

    /// <summary>
    /// The smallest signed turn from one bearing to another, in <c>[-180, 180]</c>.
    /// </summary>
    /// <remarks>
    /// Used to decide whether a course change is large enough to transmit a beacon.
    /// The result is signed, so a caller comparing magnitudes takes the absolute value.
    /// </remarks>
    /// <param name="degrees">The angle between two bearings, in degrees.</param>
    /// <returns>The equivalent angle, between -180 and 180 inclusive.</returns>
    public static double NormalizeAngleDifference(double degrees)
    {
        double result = NormalizeBearing(degrees + 180.0) - 180.0;

        // +180 and -180 describe the same turn; pick one so the comparison is stable.
        return result == -180.0 ? 180.0 : result;
    }
}
