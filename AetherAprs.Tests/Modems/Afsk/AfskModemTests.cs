// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Platform;
using AetherAprs.Tests.Helpers;

using Geo;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Modems.Afsk;

public sealed class AfskModemTests
{
    private static readonly Callsign Source = new("N0CALL");
    private static readonly Callsign Dest = new("APZ001");

    /// <summary>
    /// The profile this file runs every case under. The port settings do not carry a
    /// mode yet, so the modem resolves Bell 202; naming it here keeps each case
    /// explicit about the DSP it exercises when M4 and M5 add rows.
    /// </summary>
    private static readonly ModemProfile Bell202 = ModemProfiles.For(ModemMode.Bell202_1200);

    private static PositionPacket CreatePositionPacket() => new()
    {
        Source = Source,
        Destination = Dest,
        Location = new Coordinate(38.5, -9.10),
        Symbol = new Symbol(SymbolTable.Primary, SymbolCode.NumberSign),
        Precision = 2
    };

    private static ScriptedAudioCaptureSession CreateAudioStream(int sampleRate = 48000) => new(sampleRate);

    private static RecordingAudioPlaybackSession CreatePlayback(
        int sampleRate = 48000,
        Action<ReadOnlyMemory<float>>? onPlay = null) => new(sampleRate, onPlay);

    private static AfskModem CreateModem(
        AfskSettings settings,
        ModemProfile? profile = null,
        IAudioCaptureSession? capture = null,
        IAudioPlaybackSession? playback = null,
        IPttService? ptt = null,
        TxTiming? txTiming = null)
    {
        AfskModem modem = new(
            capture ?? CreateAudioStream(),
            playback ?? CreatePlayback(),
            ptt ?? Substitute.For<IPttService>(),
            settings,
            txTiming: txTiming ?? new TxTiming(new FixedRandom(0)));

        // Each case names the profile it runs under; the settings must resolve to it.
        Assert.Equal((profile ?? Bell202).Mode, Assert.Single(modem.Capabilities.SupportedModes));

        return modem;
    }

    [Fact]
    public void Capabilities_ReportTheProfileTheSettingsResolveTo()
    {
        AfskModem modem = CreateModem(new AfskSettings());

        Assert.Equal(Bell202.Mode, Assert.Single(modem.Capabilities.SupportedModes));
        Assert.Equal(Bell202.MinimumSampleRate, modem.Capabilities.MinimumSampleRate);
    }

    [Fact]
    public async Task DisposeAsync_DisposesTheSessionsThePortOwns()
    {
        ScriptedAudioCaptureSession capture = CreateAudioStream();
        RecordingAudioPlaybackSession playback = CreatePlayback();
        AfskModem modem = CreateModem(new AfskSettings(), capture: capture, playback: playback);

        await modem.DisposeAsync();

        // Both devices were opened for this port alone, so this modem is their only
        // owner and must close them when the port closes (ADR-0008).
        Assert.Equal(1, capture.DisposeCount);
    }

    [Fact]
    public async Task SendAsync_PttModeVox_DoesNotKeyPtt()
    {
        IPttService ptt = Substitute.For<IPttService>();
        AfskModem modem = CreateModem(new AfskSettings { PttMode = PttMode.Vox }, ptt: ptt);

        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);

        ptt.DidNotReceive().TryEngage();
        ptt.DidNotReceive().Release();
    }

    [Fact]
    public async Task SendAsync_PttModeSpeakerMic_KeysAndReleasesTheTransmitter()
    {
        List<string> order = [];
        IPttService ptt = Substitute.For<IPttService>();
        ptt.When(p => p.TryEngage()).Do(_ => order.Add("engage"));
        ptt.When(p => p.Release()).Do(_ => order.Add("release"));

        AfskModem modem = CreateModem(new AfskSettings { PttMode = PttMode.SpeakerMic }, ptt: ptt);

        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);

        Assert.Equal(["engage", "release"], order);
    }

    [Fact]
    public async Task SendAsync_AudioRouteBlocksKeying_ThrowsWithoutPlayingAndWithoutReleasing()
    {
        List<string> order = [];
        IPttService ptt = Substitute.For<IPttService>();
        ptt.TryEngage().Returns(AudioTransmitBlockReason.FocusLost);
        ptt.When(p => p.Release()).Do(_ => order.Add("release"));

        RecordingAudioPlaybackSession playback = CreatePlayback(onPlay: _ => order.Add("play"));
        AfskModem modem = CreateModem(new AfskSettings { PttMode = PttMode.SpeakerMic }, playback: playback, ptt: ptt);

        AudioRouteBlockedException exception = await Assert.ThrowsAsync<AudioRouteBlockedException>(
            () => modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken));

        // The refusal is terminal for this transmission: no audio is played into a
        // route that lost focus, and nothing was keyed that would need releasing.
        Assert.Equal(AudioTransmitBlockReason.FocusLost, exception.BlockReason);
        Assert.Empty(order);
        ptt.Received(1).TryEngage();
        ptt.DidNotReceive().Release();
    }

    [Fact]
    public async Task SendAsync_PlaysModulatedSamples_AtConfiguredLevel()
    {
        ReadOnlyMemory<float>? played = null;
        RecordingAudioPlaybackSession playback = CreatePlayback(onPlay: samples => played = samples);
        AfskModem modem = CreateModem(
            new AfskSettings { PttMode = PttMode.Vox },
            playback: playback);

        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);

        Assert.NotNull(played);
        Assert.False(played.Value.IsEmpty);

        // Peak amplitude must not exceed the configured level.
        foreach (float sample in played.Value.Span)
        {
            Assert.InRange(Math.Abs(sample), 0.0, 0.9001);
        }
    }

    [Fact]
    public async Task SendAsync_KeysPttBeforePlayback_AndReleasesAfterTail()
    {
        List<string> order = [];
        IPttService ptt = Substitute.For<IPttService>();
        ptt.When(p => p.TryEngage()).Do(_ => order.Add("engage"));
        ptt.When(p => p.Release()).Do(_ => order.Add("release"));

        RecordingAudioPlaybackSession playback = CreatePlayback(onPlay: _ => order.Add("play"));
        AfskModem modem = CreateModem(
            new AfskSettings { PttMode = PttMode.SpeakerMic, TxDelayMs = 1, TxTailMs = 1 },
            playback: playback,
            ptt: ptt);

        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);

        Assert.Equal(["engage", "play", "release"], order);
    }

    [Fact]
    public async Task SendAsync_PlaybackThrows_StillReleasesPtt()
    {
        IPttService ptt = Substitute.For<IPttService>();
        RecordingAudioPlaybackSession playback = CreatePlayback();
        playback.WriteException = new InvalidOperationException("boom");

        AfskModem modem = CreateModem(new AfskSettings { PttMode = PttMode.SpeakerMic }, playback: playback, ptt: ptt);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken));

        ptt.Received(1).TryEngage();
        ptt.Received(1).Release();
    }

    [Fact]
    public async Task SendAsync_NullPacket_Throws()
    {
        AfskModem modem = CreateModem(new AfskSettings());
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => modem.SendAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SendAsync_AfterDispose_Throws()
    {
        AfskModem modem = CreateModem(new AfskSettings());
        await modem.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SendAsync_RecentlyTransmittedFrame_IsSuppressed()
    {
        RecordingAudioPlaybackSession playback = CreatePlayback();

        AfskModem modem = CreateModem(new AfskSettings { PttMode = PttMode.Vox }, playback: playback);

        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);
        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);

        Assert.Single(playback.Blocks);
    }
}
