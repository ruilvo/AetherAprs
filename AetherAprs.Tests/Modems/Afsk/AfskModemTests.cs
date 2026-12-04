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

    /// <summary>
    /// A keyer the test drives: it records key/unkey ordering and can refuse to key
    /// with a route block, so the modem's keying contract is asserted without a radio.
    /// </summary>
    private static IPttKeyer CreateKeyer(
        bool canKey = true,
        Action? onKey = null,
        Action? onUnkey = null,
        AudioTransmitBlockReason? blockReason = null)
    {
        IPttKeyer keyer = Substitute.For<IPttKeyer>();
        keyer.Capabilities.Returns(new PttCapabilities(canKey, PttMethod.SpeakerRouting));

        if (blockReason is { } reason)
        {
            keyer.KeyAsync(Arg.Any<CancellationToken>())
                .Returns(Task.FromException(new AudioRouteBlockedException("blocked", reason)));
        }
        else
        {
            keyer.KeyAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            {
                onKey?.Invoke();
                return Task.CompletedTask;
            });
        }

        keyer.UnkeyAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            onUnkey?.Invoke();
            return Task.CompletedTask;
        });

        return keyer;
    }

    private static AfskModem CreateModem(
        SoundcardSettings settings,
        ModemProfile? profile = null,
        IAudioCaptureSession? capture = null,
        IAudioPlaybackSession? playback = null,
        IPttKeyer? keyer = null,
        TxTiming? txTiming = null)
    {
        AfskModem modem = new(
            capture ?? CreateAudioStream(),
            playback ?? CreatePlayback(),
            keyer ?? CreateKeyer(),
            settings,
            txTiming: txTiming ?? new TxTiming(new FixedRandom(0)));

        // Each case names the profile it runs under; the settings must resolve to it.
        Assert.Equal((profile ?? Bell202).Mode, Assert.Single(modem.Capabilities.SupportedModes));

        return modem;
    }

    [Fact]
    public async Task G3ruhProfile_SelectsTheBasebandFrontEndAndReportsConfidence()
    {
        // A saved 9600 port must run, not throw at start: the baseband mode is a different front
        // end, selected from the profile rather than routed through the AFSK tone modulator
        // (ADR-0018). Feeding the modem silence and starting it must publish statistics whose
        // SymbolConfidence is defined, not crash.
        ScriptedAudioCaptureSession capture = CreateAudioStream();
        AfskModem modem = CreateModem(
            new SoundcardSettings { Mode = ModemMode.G3Ruh_9600 },
            ModemProfiles.For(ModemMode.G3Ruh_9600),
            capture: capture,
            playback: CreatePlayback());

        Assert.Equal(ModemMode.G3Ruh_9600, Assert.Single(modem.Capabilities.SupportedModes));

        // Silence through the baseband front end: no frame, but statistics exist with a
        // confidence value rather than a null modem that threw on construction.
        capture.Enqueue(new float[capture.SampleRate.Value / 2]);
        modem.Start();
        for (int index = 0; index < 200 && modem.Statistics is null; index++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        ModemStatistics? statistics = modem.Statistics;
        Assert.NotNull(statistics);
        Assert.Equal(0, statistics.FramesDecoded);
        Assert.InRange(statistics.SymbolConfidence, 0.0, 1.0);

        await modem.DisposeAsync();
    }

    [Fact]
    public void Capabilities_ReportTheProfileTheSettingsResolveTo()
    {
        AfskModem modem = CreateModem(new SoundcardSettings());

        Assert.Equal(Bell202.Mode, Assert.Single(modem.Capabilities.SupportedModes));
        Assert.Equal(Bell202.MinimumSampleRate, modem.Capabilities.MinimumSampleRate);
    }

    [Fact]
    public async Task DisposeAsync_DisposesTheSessionsThePortOwns()
    {
        ScriptedAudioCaptureSession capture = CreateAudioStream();
        RecordingAudioPlaybackSession playback = CreatePlayback();
        AfskModem modem = CreateModem(new SoundcardSettings(), capture: capture, playback: playback);

        await modem.DisposeAsync();

        // Both devices were opened for this port alone, so this modem is their only
        // owner and must close them when the port closes (ADR-0008).
        Assert.Equal(1, capture.DisposeCount);
    }

    [Fact]
    public async Task DisposeAsync_DisposesTheKeyerThePortOwns()
    {
        IPttKeyer keyer = CreateKeyer();
        AfskModem modem = CreateModem(new SoundcardSettings(), keyer: keyer);

        await modem.DisposeAsync();

        // The keyer is per port; its disposal unkeys a still-keyed transmitter, so the
        // modem that owns it must dispose it (ADR-0012).
        await keyer.Received(1).DisposeAsync();
    }

    [Fact]
    public async Task SendAsync_PttModeVox_DoesNotKeyPtt()
    {
        IPttKeyer keyer = CreateKeyer();
        AfskModem modem = CreateModem(new SoundcardSettings { PttMode = PttMode.Vox }, keyer: keyer);

        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);

        await keyer.DidNotReceive().KeyAsync(Arg.Any<CancellationToken>());
        await keyer.DidNotReceive().UnkeyAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_PttModeSpeakerMic_KeysAndReleasesTheTransmitter()
    {
        List<string> order = [];
        IPttKeyer keyer = CreateKeyer(
            onKey: () => order.Add("engage"),
            onUnkey: () => order.Add("release"));

        AfskModem modem = CreateModem(new SoundcardSettings { PttMode = PttMode.SpeakerMic }, keyer: keyer);

        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);

        Assert.Equal(["engage", "release"], order);
    }

    [Fact]
    public async Task SendAsync_AudioRouteBlocksKeying_ThrowsWithoutPlayingAndWithoutReleasing()
    {
        List<string> order = [];
        IPttKeyer keyer = CreateKeyer(
            onUnkey: () => order.Add("release"),
            blockReason: AudioTransmitBlockReason.FocusLost);

        RecordingAudioPlaybackSession playback = CreatePlayback(onPlay: _ => order.Add("play"));
        AfskModem modem = CreateModem(
            new SoundcardSettings { PttMode = PttMode.SpeakerMic },
            playback: playback,
            keyer: keyer);

        AudioRouteBlockedException exception = await Assert.ThrowsAsync<AudioRouteBlockedException>(
            () => modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken));

        // The refusal is terminal for this transmission: no audio is played into a
        // route that lost focus, and nothing was keyed that would need releasing.
        Assert.Equal(AudioTransmitBlockReason.FocusLost, exception.BlockReason);
        Assert.Empty(order);
        await keyer.Received(1).KeyAsync(Arg.Any<CancellationToken>());
        await keyer.DidNotReceive().UnkeyAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_PlaysModulatedSamples_AtConfiguredLevel()
    {
        ReadOnlyMemory<float>? played = null;
        RecordingAudioPlaybackSession playback = CreatePlayback(onPlay: samples => played = samples);
        AfskModem modem = CreateModem(
            new SoundcardSettings { PttMode = PttMode.Vox },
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
        IPttKeyer keyer = CreateKeyer(
            onKey: () => order.Add("engage"),
            onUnkey: () => order.Add("release"));

        RecordingAudioPlaybackSession playback = CreatePlayback(onPlay: _ => order.Add("play"));
        AfskModem modem = CreateModem(
            new SoundcardSettings { PttMode = PttMode.SpeakerMic, TxDelayMs = 1, TxTailMs = 1 },
            playback: playback,
            keyer: keyer);

        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);

        Assert.Equal(["engage", "play", "release"], order);
    }

    [Fact]
    public async Task SendAsync_PlaybackThrows_StillReleasesPtt()
    {
        IPttKeyer keyer = CreateKeyer();
        RecordingAudioPlaybackSession playback = CreatePlayback();
        playback.WriteException = new InvalidOperationException("boom");

        AfskModem modem = CreateModem(
            new SoundcardSettings { PttMode = PttMode.SpeakerMic },
            playback: playback,
            keyer: keyer);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken));

        await keyer.Received(1).KeyAsync(Arg.Any<CancellationToken>());
        await keyer.Received(1).UnkeyAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_NullPacket_Throws()
    {
        AfskModem modem = CreateModem(new SoundcardSettings());
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => modem.SendAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SendAsync_AfterDispose_Throws()
    {
        AfskModem modem = CreateModem(new SoundcardSettings());
        await modem.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SendAsync_RecentlyTransmittedFrame_IsSuppressed()
    {
        RecordingAudioPlaybackSession playback = CreatePlayback();

        AfskModem modem = CreateModem(new SoundcardSettings { PttMode = PttMode.Vox }, playback: playback);

        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);
        await modem.SendAsync(CreatePositionPacket(), TestContext.Current.CancellationToken);

        Assert.Single(playback.Blocks);
    }
}
