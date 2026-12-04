// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Modems;
using AetherAprs.Models.Quantities;

using Xunit;

namespace AetherAprs.Tests.Modems;

public sealed class ModemProfileTests
{
    [Fact]
    public void EveryMode_HasAnExplicitNumericValue()
    {
        Assert.Equal(1, (int)ModemMode.Bell202_1200);
        Assert.Equal(2, (int)ModemMode.Hf300);
        Assert.Equal(3, (int)ModemMode.G3Ruh_9600);
    }

    [Fact]
    public void EveryMode_HasADescriptor()
    {
        foreach (ModemMode mode in Enum.GetValues<ModemMode>())
        {
            ModemProfile profile = ModemProfiles.For(mode);

            Assert.Equal(mode, profile.Mode);
            Assert.Equal(Hertz.Zero, profile.TuneOffset);
        }
    }

    [Fact]
    public void Bell2021200_MatchesTheHistoricalConstants()
    {
        ModemProfile profile = ModemProfiles.For(ModemMode.Bell202_1200);

        Assert.Equal(BaudRate.From(1200), profile.Baud);
        Assert.Equal(Hertz.From(1200.0), profile.MarkFrequency);
        Assert.Equal(Hertz.From(2200.0), profile.SpaceFrequency);
        Assert.Equal(Hertz.Zero, profile.Deviation);
        Assert.False(profile.Scrambled);
        Assert.Equal(DetectorKind.Correlator, profile.Detector);
    }

    [Fact]
    public void Hf300_MatchesTheAdrNumbers()
    {
        ModemProfile profile = ModemProfiles.For(ModemMode.Hf300);

        Assert.Equal(BaudRate.From(300), profile.Baud);
        Assert.Equal(Hertz.From(1600.0), profile.MarkFrequency);
        Assert.Equal(Hertz.From(1800.0), profile.SpaceFrequency);
        Assert.Equal(200.0, profile.SpaceFrequency.Value - profile.MarkFrequency.Value);
        Assert.Equal(Hertz.Zero, profile.Deviation);
        Assert.False(profile.Scrambled);
        Assert.Equal(Hertz.Zero, profile.TuneOffset);
    }

    [Fact]
    public void Hf300_UsesTheCorrelatorTheMeasurementChose()
    {
        // ADR-0015 proposed the discriminator for HF, and T-046 built it, but T-049's measured
        // channel showed the discriminator's soft value is too slow for the shared timing loop
        // at 300 baud. The correlator on the same tone pair meets the HF bar, so it is the
        // catalog choice; the discriminator stays selectable by a profile (T-051 records the
        // falsification). This assertion stops a future "simplification" back to the loss.
        ModemProfile profile = ModemProfiles.For(ModemMode.Hf300);

        Assert.Equal(DetectorKind.Correlator, profile.Detector);
        Assert.Equal(DetectorKind.Correlator, ModemProfiles.For(ModemMode.Bell202_1200).Detector);
    }

    [Fact]
    public void EveryDescriptor_IsSelfConsistent()
    {
        foreach (ModemMode mode in Enum.GetValues<ModemMode>())
        {
            ModemProfile profile = ModemProfiles.For(mode);

            if (profile.Deviation != Hertz.Zero)
            {
                // Baseband FSK: no tone pair, a deviation from the channel centre.
                Assert.Equal(Hertz.Zero, profile.MarkFrequency);
                Assert.Equal(Hertz.Zero, profile.SpaceFrequency);
                continue;
            }

            // AFSK: the shift lives in the tone pair.
            Assert.NotEqual(Hertz.Zero, profile.MarkFrequency);
            Assert.NotEqual(Hertz.Zero, profile.SpaceFrequency);
        }
    }
}
