// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;
using AetherAprs.Models.Quantities;
using AetherAprs.Modems;

using Xunit;

namespace AetherAprs.Tests.Configuration;

public sealed class SoundcardSettingsTests
{
    [Fact]
    public void NewInstance_HasDocumentedDefaults()
    {
        SoundcardSettings settings = new();

        Assert.Equal(PttMode.Vox, settings.PttMode);
        Assert.Equal(SoundcardSettings.DefaultTxDelayMs, settings.TxDelayMs);
        Assert.Equal(SoundcardSettings.DefaultTxTailMs, settings.TxTailMs);
        Assert.Equal(SoundcardSettings.DefaultSlotTimeMs, settings.SlotTimeMs);
        Assert.Equal(SoundcardSettings.DefaultPersist, settings.Persist);
        Assert.Equal(SoundcardSettings.DefaultMode, settings.Mode);
        Assert.Equal(SoundcardSettings.DefaultTuneOffset, settings.TuneOffset);

        // FX.25 transmit is off unless the operator opts in. A port that was never
        // configured under a build that knows FX.25 has a null preference, and null means
        // plain frames (ADR-0014 rule 2).
        Assert.Null(settings.Fx25);
    }

    [Fact]
    public void Fx25_TransmitEnabled_IsOffByDefault()
    {
        Fx25Settings fx25 = new();

        Assert.False(fx25.TransmitEnabled);
    }

    [Theory]
    [InlineData(PttMode.Vox)]
    [InlineData(PttMode.SpeakerMic)]
    public void PttMode_ValidValues_AreAccepted(PttMode mode)
    {
        SoundcardSettings settings = new() { PttMode = mode };
        Assert.Equal(mode, settings.PttMode);
    }

    [Fact]
    public void PttMode_InvalidValue_Throws()
    {
        SoundcardSettings settings = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.PttMode = (PttMode)99);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void TxDelayMs_Negative_Throws(int value)
    {
        SoundcardSettings settings = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.TxDelayMs = value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(300)]
    public void TxDelayMs_NonNegative_IsAccepted(int value)
    {
        SoundcardSettings settings = new() { TxDelayMs = value };
        Assert.Equal(value, settings.TxDelayMs);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void TxTailMs_Negative_Throws(int value)
    {
        SoundcardSettings settings = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.TxTailMs = value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    public void TxTailMs_NonNegative_IsAccepted(int value)
    {
        SoundcardSettings settings = new() { TxTailMs = value };
        Assert.Equal(value, settings.TxTailMs);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void SlotTimeMs_Negative_Throws(int value)
    {
        SoundcardSettings settings = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SlotTimeMs = value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void SlotTimeMs_NonNegative_IsAccepted(int value)
    {
        SoundcardSettings settings = new() { SlotTimeMs = value };
        Assert.Equal(value, settings.SlotTimeMs);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(256)]
    public void Persist_OutsideByteRange_Throws(int value)
    {
        SoundcardSettings settings = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.Persist = value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(63)]
    [InlineData(255)]
    public void Persist_WithinByteRange_IsAccepted(int value)
    {
        SoundcardSettings settings = new() { Persist = value };
        Assert.Equal(value, settings.Persist);
    }

    [Fact]
    public void Mode_AnyModemMode_IsAccepted()
    {
        SoundcardSettings settings = new() { Mode = ModemMode.Bell202_1200 };
        Assert.Equal(ModemMode.Bell202_1200, settings.Mode);
    }

    [Fact]
    public void TuneOffset_AnyHertz_IsAccepted()
    {
        Hertz offset = Hertz.From(100);
        SoundcardSettings settings = new() { TuneOffset = offset };
        Assert.Equal(offset, settings.TuneOffset);
    }
}
