// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Models;

/// <summary>
/// Field and cross-field rules for <see cref="BeaconConfig"/>.
/// </summary>
/// <remarks>
/// The rules live here rather than only in the page so every writer is bound by
/// them: the settings page, the persistence boundary, and a future importer. The
/// per-mode editors narrow some ranges further; these are the values the
/// application is willing to persist and transmit at all.
/// </remarks>
public static class BeaconConfigValidation
{
    /// <summary>
    /// Shortest beacon interval the application accepts, in seconds.
    /// </summary>
    /// <remarks>
    /// Below this the transmitter would be keyed faster than the APRS channel
    /// access rules allow, so a negative or tiny value is a transmit storm rather
    /// than a fast-moving station.
    /// </remarks>
    public const int MinIntervalSeconds = 10;

    /// <summary>
    /// Longest accepted beacon interval, in seconds (24 hours).
    /// </summary>
    public const int MaxIntervalSeconds = 86_400;

    /// <summary>
    /// Smallest accepted speed threshold, in km/h.
    /// </summary>
    public const double MinSpeedThresholdKmh = 0;

    /// <summary>
    /// Largest accepted speed threshold, in km/h.
    /// </summary>
    public const double MaxSpeedThresholdKmh = 500;

    /// <summary>
    /// Smallest accepted course-change threshold, in degrees.
    /// Zero disables course-change triggered beaconing.
    /// </summary>
    public const int MinCourseChangeThresholdDegrees = 0;

    /// <summary>
    /// Largest accepted course-change threshold, in degrees.
    /// </summary>
    public const int MaxCourseChangeThresholdDegrees = 360;

    /// <summary>
    /// Smallest accepted minimum-distance value, in meters.
    /// </summary>
    public const int MinMinimumDistanceMeters = 0;

    /// <summary>
    /// Largest accepted minimum-distance value, in meters.
    /// </summary>
    public const int MaxMinimumDistanceMeters = 100_000;

    /// <summary>
    /// Longest accepted beacon comment, in characters (APRS spec limit).
    /// </summary>
    public const int MaxBeaconCommentLength = 43;

    /// <summary>
    /// Validates and returns a beacon interval.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinIntervalSeconds"/>..
    /// <see cref="MaxIntervalSeconds"/>.
    /// </exception>
    public static int Interval(int value, string parameterName)
    {
        if (!IsValidInterval(value))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                value,
                $"Beacon interval must be between {MinIntervalSeconds} and {MaxIntervalSeconds} seconds.");
        }

        return value;
    }

    /// <summary>
    /// Validates and returns a speed threshold.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinSpeedThresholdKmh"/>..
    /// <see cref="MaxSpeedThresholdKmh"/>.
    /// </exception>
    public static double SpeedThreshold(double value, string parameterName)
    {
        if (!IsValidSpeedThreshold(value))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                value,
                $"Speed threshold must be between {MinSpeedThresholdKmh} and {MaxSpeedThresholdKmh} km/h.");
        }

        return value;
    }

    /// <summary>
    /// Validates and returns a course-change threshold.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinCourseChangeThresholdDegrees"/>..
    /// <see cref="MaxCourseChangeThresholdDegrees"/>.
    /// </exception>
    public static int CourseChangeThreshold(int value)
    {
        if (!IsValidCourseChangeThreshold(value))
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                value,
                $"Course change threshold must be between {MinCourseChangeThresholdDegrees} and {MaxCourseChangeThresholdDegrees} degrees.");
        }

        return value;
    }

    /// <summary>
    /// Validates and returns a minimum distance.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinMinimumDistanceMeters"/>..
    /// <see cref="MaxMinimumDistanceMeters"/>.
    /// </exception>
    public static int MinimumDistance(int value)
    {
        if (!IsValidMinimumDistance(value))
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                value,
                $"Minimum distance must be between {MinMinimumDistanceMeters} and {MaxMinimumDistanceMeters} meters.");
        }

        return value;
    }

    /// <summary>
    /// Validates and returns a beacon comment.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The value is longer than <see cref="MaxBeaconCommentLength"/>.
    /// </exception>
    public static string? Comment(string? value)
    {
        if (!IsValidComment(value))
        {
            throw new ArgumentException(
                $"Beacon comment cannot exceed {MaxBeaconCommentLength} characters.",
                nameof(value));
        }

        return value;
    }

    /// <summary>Whether an interval is inside the accepted range.</summary>
    public static bool IsValidInterval(int value) =>
        value is >= MinIntervalSeconds and <= MaxIntervalSeconds;

    /// <summary>Whether a speed threshold is inside the accepted range.</summary>
    public static bool IsValidSpeedThreshold(double value) =>
        double.IsFinite(value)
        && value >= MinSpeedThresholdKmh
        && value <= MaxSpeedThresholdKmh;

    /// <summary>Whether a course-change threshold is inside the accepted range.</summary>
    public static bool IsValidCourseChangeThreshold(int value) =>
        value is >= MinCourseChangeThresholdDegrees and <= MaxCourseChangeThresholdDegrees;

    /// <summary>Whether a minimum distance is inside the accepted range.</summary>
    public static bool IsValidMinimumDistance(int value) =>
        value is >= MinMinimumDistanceMeters and <= MaxMinimumDistanceMeters;

    /// <summary>Whether a comment fits the APRS limit.</summary>
    public static bool IsValidComment(string? value) =>
        value is null || value.Length <= MaxBeaconCommentLength;

    /// <summary>
    /// Whether the two speed thresholds define a band: the slow one must stay
    /// below the fast one, otherwise the normal range is empty or inverted.
    /// </summary>
    public static bool HasOrderedSpeedThresholds(double slowThresholdKmh, double fastThresholdKmh) =>
        slowThresholdKmh < fastThresholdKmh;

    /// <summary>
    /// Whether the three intervals shrink as speed grows: a fast interval longer
    /// than the normal one would report a fast-moving station less often.
    /// </summary>
    public static bool HasOrderedIntervals(int slowSeconds, int normalSeconds, int fastSeconds) =>
        fastSeconds <= normalSeconds && normalSeconds <= slowSeconds;

    /// <summary>
    /// Enforces the cross-field rules that a single property setter cannot check.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The speed thresholds are not ordered, or the intervals do not shrink with speed.
    /// </exception>
    public static void EnsureValid(BeaconConfig configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (!HasOrderedSpeedThresholds(
            configuration.SlowSpeedThresholdKmh,
            configuration.FastSpeedThresholdKmh))
        {
            throw new ArgumentException(
                "The slow speed threshold must be lower than the fast speed threshold.",
                nameof(configuration));
        }

        if (!HasOrderedIntervals(
            configuration.SlowIntervalSeconds,
            configuration.NormalIntervalSeconds,
            configuration.FastIntervalSeconds))
        {
            throw new ArgumentException(
                "Beacon intervals must shrink with speed: fast must not exceed normal, and normal must not exceed slow.",
                nameof(configuration));
        }
    }

    /// <summary>
    /// Returns a configuration that satisfies every rule, clamping values that a
    /// stored row supplied outside the accepted range.
    /// </summary>
    /// <remarks>
    /// This is the read path: a hand-edited or legacy row must not stop beaconing.
    /// A write always validates instead of clamping, so a bad edit is reported to
    /// its author rather than silently corrected on the next restart.
    /// </remarks>
    public static BeaconConfig Sanitize(BeaconConfig configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        int slowSeconds = Clamp(configuration.SlowIntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds);
        int normalSeconds = Math.Min(
            Clamp(configuration.NormalIntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds),
            slowSeconds);
        int fastSeconds = Math.Min(
            Clamp(configuration.FastIntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds),
            normalSeconds);

        double slowSpeed = Clamp(configuration.SlowSpeedThresholdKmh);
        double fastSpeed = Clamp(configuration.FastSpeedThresholdKmh);
        if (slowSpeed >= fastSpeed)
        {
            fastSpeed = slowSpeed < MaxSpeedThresholdKmh ? slowSpeed + 1 : MaxSpeedThresholdKmh;
            slowSpeed = fastSpeed > MinSpeedThresholdKmh ? fastSpeed - 1 : MinSpeedThresholdKmh;
        }

        return configuration with
        {
            SlowIntervalSeconds = slowSeconds,
            NormalIntervalSeconds = normalSeconds,
            FastIntervalSeconds = fastSeconds,
            SlowSpeedThresholdKmh = slowSpeed,
            FastSpeedThresholdKmh = fastSpeed,
            CourseChangeThresholdDegrees = Clamp(
                configuration.CourseChangeThresholdDegrees,
                MinCourseChangeThresholdDegrees,
                MaxCourseChangeThresholdDegrees),
            MinimumDistanceMeters = Clamp(
                configuration.MinimumDistanceMeters,
                MinMinimumDistanceMeters,
                MaxMinimumDistanceMeters),
            BeaconComment = TruncateComment(configuration.BeaconComment),
        };
    }

    /// <summary>Clamps a raw interval value into the accepted range.</summary>
    public static int ClampInterval(int value) => Clamp(value, MinIntervalSeconds, MaxIntervalSeconds);

    /// <summary>Clamps a raw speed threshold into the accepted range.</summary>
    public static double ClampSpeedThreshold(double value) =>
        double.IsFinite(value) ? Clamp(value) : MinSpeedThresholdKmh;

    /// <summary>Clamps a raw course-change threshold into the accepted range.</summary>
    public static int ClampCourseChangeThreshold(int value) =>
        Clamp(value, MinCourseChangeThresholdDegrees, MaxCourseChangeThresholdDegrees);

    /// <summary>Clamps a raw minimum distance into the accepted range.</summary>
    public static int ClampMinimumDistance(int value) =>
        Clamp(value, MinMinimumDistanceMeters, MaxMinimumDistanceMeters);

    /// <summary>Truncates a raw comment to the APRS limit.</summary>
    public static string? TruncateComment(string? value) =>
        value is null || value.Length <= MaxBeaconCommentLength
            ? value
            : value[..MaxBeaconCommentLength];

    private static int Clamp(int value, int minimum, int maximum) =>
        Math.Clamp(value, minimum, maximum);

    private static double Clamp(double value) =>
        Math.Clamp(value, MinSpeedThresholdKmh, MaxSpeedThresholdKmh);
}
