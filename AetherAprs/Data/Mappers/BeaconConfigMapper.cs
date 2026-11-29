// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Data.Entities;
using AetherAprs.Models;

namespace AetherAprs.Data.Mappers;

internal static class BeaconConfigMapper
{
    public static BeaconConfigRecord ToRecord(BeaconConfig config) => new()
    {
        Mode = config.Mode,
        DisplayName = config.DisplayName,
        SlowIntervalSeconds = config.SlowIntervalSeconds,
        NormalIntervalSeconds = config.NormalIntervalSeconds,
        FastIntervalSeconds = config.FastIntervalSeconds,
        FastSpeedThresholdKmh = config.FastSpeedThresholdKmh,
        SlowSpeedThresholdKmh = config.SlowSpeedThresholdKmh,
        CourseChangeThresholdDegrees = config.CourseChangeThresholdDegrees,
        MinimumDistanceMeters = config.MinimumDistanceMeters,
        BeaconComment = config.BeaconComment
    };

    /// <summary>
    /// Reads a row into the domain type, clamping values a hand edit or an older
    /// build stored outside the accepted range so one bad row cannot stop beaconing.
    /// </summary>
    public static BeaconConfig ToConfig(BeaconConfigRecord record) => BeaconConfigValidation.Sanitize(new()
    {
        Mode = record.Mode,
        DisplayName = record.DisplayName,
        SlowIntervalSeconds = BeaconConfigValidation.ClampInterval(record.SlowIntervalSeconds),
        NormalIntervalSeconds = BeaconConfigValidation.ClampInterval(record.NormalIntervalSeconds),
        FastIntervalSeconds = BeaconConfigValidation.ClampInterval(record.FastIntervalSeconds),
        FastSpeedThresholdKmh = BeaconConfigValidation.ClampSpeedThreshold(record.FastSpeedThresholdKmh),
        SlowSpeedThresholdKmh = BeaconConfigValidation.ClampSpeedThreshold(record.SlowSpeedThresholdKmh),
        CourseChangeThresholdDegrees = BeaconConfigValidation.ClampCourseChangeThreshold(record.CourseChangeThresholdDegrees),
        MinimumDistanceMeters = BeaconConfigValidation.ClampMinimumDistance(record.MinimumDistanceMeters),
        BeaconComment = BeaconConfigValidation.TruncateComment(record.BeaconComment),
    });

    /// <summary>
    /// Copies a validated configuration onto its row. Callers validate first, so a
    /// stored row always satisfies the rules the editors enforce.
    /// </summary>
    public static void CopyTo(BeaconConfigRecord target, BeaconConfig config)
    {
        target.DisplayName = config.DisplayName;
        target.SlowIntervalSeconds = config.SlowIntervalSeconds;
        target.NormalIntervalSeconds = config.NormalIntervalSeconds;
        target.FastIntervalSeconds = config.FastIntervalSeconds;
        target.FastSpeedThresholdKmh = config.FastSpeedThresholdKmh;
        target.SlowSpeedThresholdKmh = config.SlowSpeedThresholdKmh;
        target.CourseChangeThresholdDegrees = config.CourseChangeThresholdDegrees;
        target.MinimumDistanceMeters = config.MinimumDistanceMeters;
        target.BeaconComment = config.BeaconComment;
    }
}
