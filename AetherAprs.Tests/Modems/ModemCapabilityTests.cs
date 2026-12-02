// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;
using AetherAprs.Modems.Aprs;
using AetherAprs.Modems.Kiss;
using AetherAprs.Services.Platform;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Modems;

/// <summary>
/// A capability is a fact the settings UI renders instead of guessing (ADR-0005),
/// so every modem must answer it before it is started and without probing.
/// </summary>
public sealed class ModemCapabilityTests
{
    private const string AfskKind = "afsK";
    private const string KissKind = "kiss";
    private const string AprsIsKind = "aprs-is";

    private static readonly Callsign Station = new("N0CALL");

    public static TheoryData<string> ModemKinds => [AfskKind, KissKind, AprsIsKind];

    [Theory]
    [MemberData(nameof(ModemKinds))]
    public async Task EveryModem_ReportsItsOwnMode(string kind)
    {
        IAprsModem modem = CreateModem(kind);
        await using IAsyncDisposable? owned = modem as IAsyncDisposable;

        IReadOnlyList<ModemMode> expected = kind == AfskKind
            ? [ModemProfiles.For(ModemMode.Bell202_1200).Mode]
            : [];

        Assert.Equal(expected, modem.Capabilities.SupportedModes);
    }

    [Theory]
    [InlineData(KissKind)]
    [InlineData(AprsIsKind)]
    public async Task NoModem_ClaimsAModeItCannotDecode(string kind)
    {
        IAprsModem modem = CreateModem(kind);
        await using IAsyncDisposable? owned = modem as IAsyncDisposable;

        Assert.Empty(modem.Capabilities.SupportedModes);

        // No sample-rate floor either: the modem never sees a sample.
        Assert.Null(modem.Capabilities.MinimumSampleRate);
    }

    [Fact]
    public async Task AfskModem_ReportsTheProfilesSampleRateFloor()
    {
        IAprsModem modem = CreateModem(AfskKind);
        await using IAsyncDisposable? owned = modem as IAsyncDisposable;

        Assert.Equal(
            ModemProfiles.For(ModemMode.Bell202_1200).MinimumSampleRate,
            modem.Capabilities.MinimumSampleRate);
    }

    [Theory]
    [InlineData(true, PttMode.SpeakerMic, true)]
    [InlineData(true, PttMode.Vox, false)]
    [InlineData(false, PttMode.SpeakerMic, false)]
    public async Task AfskModem_ReportsTheKeyerItCanActuallyUse(
        bool platformSupportsPhysicalPtt,
        PttMode pttMode,
        bool expected)
    {
        IAudioStreamService audioStream = CreateAudioStream();
        IAudioPlaybackService playback = Substitute.For<IAudioPlaybackService>();
        IPttService ptt = Substitute.For<IPttService>();
        ptt.SupportsPhysicalPtt.Returns(platformSupportsPhysicalPtt);

        await using AfskModem modem = new(
            audioStream,
            playback,
            ptt,
            new AfskSettings { PttMode = pttMode });

        Assert.Equal(expected, modem.Capabilities.CanKeyTransmitter);
    }

    [Theory]
    [InlineData(AfskKind, false)]
    [InlineData(KissKind, false)]
    [InlineData(AprsIsKind, true)]
    public async Task OnlyTheNetworkModem_RequiresANetworkConnection(string kind, bool expected)
    {
        IAprsModem modem = CreateModem(kind);
        await using IAsyncDisposable? owned = modem as IAsyncDisposable;

        Assert.Equal(expected, modem.Capabilities.RequiresNetworkConnection);
    }

    [Theory]
    [InlineData(ModemMode.Bell202_1200, 8000)]
    [InlineData(ModemMode.Hf300, 8000)]
    [InlineData(ModemMode.G3Ruh_9600, 44100)]
    public void EveryMode_HasTheSampleRateFloorItsAdrStates(ModemMode mode, int floor)
    {
        // ADR-0017: the floor is a profile fact, and it is a refusal threshold.
        Assert.Equal(SampleRate.FromDevice(floor), ModemProfiles.For(mode).MinimumSampleRate);
    }

    private static IAprsModem CreateModem(string kind) => kind switch
    {
        AfskKind => CreateAfskModem(),
        KissKind => CreateKissModem(),
        AprsIsKind => new AprsIsModem(
            "rotate.aprs2.net",
            14580,
            Station,
            passcode: "-1"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown modem kind."),
    };

    private static AfskModem CreateAfskModem() => new(
        CreateAudioStream(),
        Substitute.For<IAudioPlaybackService>(),
        Substitute.For<IPttService>(),
        new AfskSettings());

    private static AprsRfModem CreateKissModem() => new(
        new KissModem(new MemoryStream()),
        loggerFactory: null);

    private static IAudioStreamService CreateAudioStream()
    {
        IAudioStreamService stream = Substitute.For<IAudioStreamService>();
        stream.SampleRate.Returns(SampleRate.CdAudioHertz);
        return stream;
    }
}
