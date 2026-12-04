// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Services.Audio;

using Xunit;

namespace AetherAprs.Tests.Services.Audio;

/// <summary>
/// The minimum-sample-rate gate is the only hard gate the app applies (ADR-0017, ADR-0019): a
/// mode whose floor a device cannot meet is refused at save time, and every other judgement
/// about whether the analogue path can carry a signal is left to the operator and the
/// statistics. Each case is a domain result, never a bool or an exception.
/// </summary>
public sealed class MinimumSampleRateGateTests
{
    [Fact]
    public void BelowTheFloor_IsRefusedWithBothRates()
    {
        ModemProfile profile = ModemProfiles.For(ModemMode.G3Ruh_9600);
        SampleRate reported = SampleRate.FromDevice(32000);

        MinimumSampleRateGate.Result result = MinimumSampleRateGate.Evaluate(profile, reported);

        MinimumSampleRateGate.Result.TooLow tooLow = Assert.IsType<MinimumSampleRateGate.Result.TooLow>(result);
        Assert.Equal(profile.MinimumSampleRate, tooLow.Required);
        Assert.Equal(reported, tooLow.Reported);
        Assert.True(tooLow.Required.Value > tooLow.Reported.Value);
    }

    [Fact]
    public void AtTheFloor_IsAllowed()
    {
        // "Minimum" is inclusive: a device that reports exactly the floor carries the mode. An
        // off-by-one here would refuse a device that meets the documented minimum.
        foreach (ModemMode mode in Enum.GetValues<ModemMode>())
        {
            ModemProfile profile = ModemProfiles.For(mode);

            MinimumSampleRateGate.Result result =
                MinimumSampleRateGate.Evaluate(profile, profile.MinimumSampleRate);

            Assert.IsType<MinimumSampleRateGate.Result.Allowed>(result);
        }
    }

    [Fact]
    public void EveryMode_HasAFloor()
    {
        foreach (ModemMode mode in Enum.GetValues<ModemMode>())
        {
            ModemProfile profile = ModemProfiles.For(mode);

            Assert.True(
                profile.MinimumSampleRate.Value > 0,
                $"{mode} answers a zero sample-rate floor, so nothing would be refused.");
        }
    }
}
