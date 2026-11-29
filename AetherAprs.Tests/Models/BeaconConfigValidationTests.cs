// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models;

using Xunit;

namespace AetherAprs.Tests.Models;

public sealed class BeaconConfigValidationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-30)]
    [InlineData(BeaconConfigValidation.MinIntervalSeconds - 1)]
    [InlineData(BeaconConfigValidation.MaxIntervalSeconds + 1)]
    public void Interval_OutOfRange_IsRejected(int seconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = BeaconConfig.CreateCustomPreset() with { FastIntervalSeconds = seconds };
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(BeaconConfigValidation.MaxCourseChangeThresholdDegrees + 1)]
    public void CourseChangeThreshold_OutOfRange_IsRejected(int degrees)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = BeaconConfig.CreateCustomPreset() with { CourseChangeThresholdDegrees = degrees };
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(BeaconConfigValidation.MaxMinimumDistanceMeters + 1)]
    public void MinimumDistance_OutOfRange_IsRejected(int meters)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = BeaconConfig.CreateCustomPreset() with { MinimumDistanceMeters = meters };
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(BeaconConfigValidation.MaxSpeedThresholdKmh + 1)]
    [InlineData(double.NaN)]
    public void SpeedThreshold_OutOfRange_IsRejected(double kmh)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = BeaconConfig.CreateCustomPreset() with { FastSpeedThresholdKmh = kmh };
        });
    }

    [Fact]
    public void Comment_LongerThanTheAprsLimit_IsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            _ = BeaconConfig.CreateCustomPreset() with
            {
                BeaconComment = new string('x', BeaconConfigValidation.MaxBeaconCommentLength + 1),
            };
        });
    }

    [Fact]
    public void Comment_AtTheAprsLimit_IsAccepted()
    {
        string comment = new('x', BeaconConfigValidation.MaxBeaconCommentLength);

        BeaconConfig configuration = BeaconConfig.CreateCustomPreset() with { BeaconComment = comment };

        Assert.Equal(comment, configuration.BeaconComment);
    }

    [Fact]
    public void EnsureValid_WhenTheSlowThresholdIsNotBelowTheFastOne_Throws()
    {
        BeaconConfig configuration = BeaconConfig.CreateCustomPreset() with
        {
            SlowSpeedThresholdKmh = 60,
            FastSpeedThresholdKmh = 40,
        };

        Assert.Throws<ArgumentException>(configuration.EnsureValid);
    }

    [Fact]
    public void EnsureValid_WhenTheIntervalsGrowWithSpeed_Throws()
    {
        BeaconConfig configuration = BeaconConfig.CreateCustomPreset() with
        {
            SlowIntervalSeconds = 300,
            NormalIntervalSeconds = 600,
            FastIntervalSeconds = 120,
        };

        Assert.Throws<ArgumentException>(configuration.EnsureValid);
    }

    [Fact]
    public void EveryPresetSatisfiesEveryRule()
    {
        BeaconConfig.CreateWalkPreset().EnsureValid();
        BeaconConfig.CreateDrivePreset().EnsureValid();
        BeaconConfig.CreateCustomPreset().EnsureValid();
    }

    [Fact]
    public void Sanitize_OrdersValuesThatAreEachAcceptableOnTheirOwn()
    {
        // The interval and speed bands can be inverted even though every individual
        // value passes its setter. The read path must still produce a usable
        // configuration, because a stored row can supply any combination.
        BeaconConfig stored = BeaconConfigValidation.Sanitize(
            BeaconConfig.CreateCustomPreset() with
            {
                SlowIntervalSeconds = 30,
                NormalIntervalSeconds = 3600,
                FastIntervalSeconds = 20,
                SlowSpeedThresholdKmh = 90,
                FastSpeedThresholdKmh = 10,
            });

        Assert.True(BeaconConfigValidation.HasOrderedIntervals(
            stored.SlowIntervalSeconds,
            stored.NormalIntervalSeconds,
            stored.FastIntervalSeconds));
        Assert.True(BeaconConfigValidation.HasOrderedSpeedThresholds(
            stored.SlowSpeedThresholdKmh,
            stored.FastSpeedThresholdKmh));
        stored.EnsureValid();
    }
}
