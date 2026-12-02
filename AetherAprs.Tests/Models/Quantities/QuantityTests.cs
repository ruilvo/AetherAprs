// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

using AetherAprs.Models.Quantities;
using AetherAprs.Tests.Architecture;

using Xunit;

namespace AetherAprs.Tests.Models.Quantities;

public sealed class QuantityTests
{
    [Theory]
    [InlineData(0.0)]
    [InlineData(1200.0)]
    [InlineData(2200.0)]
    public void Hertz_ValidValues_NameAFrequency(double value)
    {
        Assert.True(Hertz.TryCreate(value, out Hertz hertz));
        Assert.Equal(value, hertz.Value);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Hertz_InvalidValues_AreRejected(double value) =>
        Assert.False(Hertz.TryCreate(value, out _));

    [Fact]
    public void Hertz_Zero_IsTheNeutralFrequency() =>
        Assert.Equal(0.0, Hertz.Zero.Value);

    [Fact]
    public void Hertz_EqualityAndHashCode_Agree()
    {
        Assert.Equal(Hertz.From(1200.0), Hertz.From(1200.0));
        Assert.NotEqual(Hertz.From(1200.0), Hertz.From(2200.0));
        Assert.Equal(Hertz.From(2200.0).GetHashCode(), Hertz.From(2200.0).GetHashCode());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(300)]
    [InlineData(1200)]
    [InlineData(9600)]
    public void BaudRate_ValidValues_NameASymbolRate(int value)
    {
        Assert.True(BaudRate.TryCreate(value, out BaudRate baudRate));
        Assert.Equal(value, baudRate.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BaudRate_InvalidValues_AreRejected(int value) =>
        Assert.False(BaudRate.TryCreate(value, out _));

    [Fact]
    public void BaudRate_EqualityAndHashCode_Agree()
    {
        Assert.Equal(BaudRate.From(1200), BaudRate.From(1200));
        Assert.NotEqual(BaudRate.From(1200), BaudRate.From(9600));
        Assert.Equal(BaudRate.From(9600).GetHashCode(), BaudRate.From(9600).GetHashCode());
    }

    [Theory]
    [InlineData(8000)]
    [InlineData(44100)]
    [InlineData(48000)]
    public void SampleRate_ValidValues_NameARate(int value)
    {
        Assert.True(SampleRate.TryCreate(value, out SampleRate sampleRate));
        Assert.Equal(value, sampleRate.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void SampleRate_InvalidValues_AreRejected(int value) =>
        Assert.False(SampleRate.TryCreate(value, out _));

    [Fact]
    public void SampleRate_EqualityAndHashCode_Agree()
    {
        Assert.Equal(SampleRate.FromDevice(44100), SampleRate.FromDevice(44100));
        Assert.NotEqual(SampleRate.FromDevice(44100), SampleRate.FromDevice(48000));
        Assert.Equal(SampleRate.FromDevice(48000).GetHashCode(), SampleRate.FromDevice(48000).GetHashCode());
    }

    [Fact]
    public void SampleRate_CdAudio_IsTheSingleHomeForTheCdRate() =>
        Assert.Equal(SampleRate.CdAudioHertz, SampleRate.CdAudio.Value);

    [Theory]
    [InlineData(0)]
    [InlineData(-44100)]
    public void SampleRate_FromDevice_ThrowsOnAnImpossibleRate(int value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SampleRate.FromDevice(value));

    [Fact]
    public void EverySampleRateLiteral_HasOneHome()
    {
        const string home = "AetherAprs/Models/Quantities/SampleRate.cs";

        IReadOnlyList<ScannedSource> offenders =
        [
            .. SourceScanner.ReadProductionSources()
                .Where(source => source.Text.Contains("44100", StringComparison.Ordinal))
                .Where(source => !string.Equals(source.RelativePath, home, StringComparison.Ordinal)),
        ];

        Assert.True(
            offenders.Count == 0,
            "44100 appears outside " + home + " in: "
                + string.Join(", ", offenders.Select(source => source.RelativePath)));
    }
}
