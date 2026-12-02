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
using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;
using AetherAprs.Modems.Aprs;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Tests.Helpers;

using Geo;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Seams;

/// <summary>
/// Invariant: the statistics a consumer reads are the ones the running modem
/// published, and a frame that failed its FCS is reported as a rejection instead of
/// disappearing into silence.
/// </summary>
public sealed class ModemStatisticsSeamTests
{
    private static readonly Callsign Source = new("N0CALL");

    private static readonly Callsign Destination = new("APZ001");

    [Fact]
    public async Task Statistics_ArePublishedFromTheModemThatOwnsThem()
    {
        Guid portId = Guid.NewGuid();
        PortConfig port = CreateKissPort(portId);
        using TempAppDatabase db = TempAppDatabase.Create(port);
        ScriptedTelemetryModem modem = new();
        await using PortSessionManager manager = TestSessionManager.Create(new SingleModemFactory(modem));
        await using TestPortService.PortRuntime runtime = CreateRuntime(db, manager);
        await runtime.Service.InitializeAsync(TestContext.Current.CancellationToken);

        await runtime.Service.SetPortEnabledAsync(portId, true);

        // The modem owns the counters; the telemetry surface may only read them.
        modem.Publish(CreateStatistics(framesDecoded: 2, framesRejectedByFcs: 0));

        ModemStatistics? read = runtime.Telemetry.GetStatistics(portId);

        Assert.Same(modem.Statistics, read);
        Assert.NotNull(read);
        Assert.Equal(2, read.FramesDecoded);

        // A port with no session has no modem to answer, so the projection says so
        // instead of inventing a zeroed snapshot nobody measured.
        Assert.Null(runtime.Telemetry.GetStatistics(Guid.NewGuid()));
    }

    [Fact]
    public void AFailureToDecode_IsVisibleAsARejectionNotAsSilence()
    {
        byte[] frame = Ax25Serializer.Serialize(CreatePositionPacket());

        AfskModem accepted = CreateModem(out AudioStream acceptedStream);
        accepted.Start();
        Feed(acceptedStream, HdlcFramer.Encode(frame));

        ModemStatistics? decoded = accepted.Statistics;
        Assert.NotNull(decoded);
        Assert.Equal(1, decoded.FramesDecoded);
        Assert.Equal(0, decoded.FramesRejectedByFcs);

        // One flipped payload bit keeps the framing intact but breaks the FCS, so the
        // only visible difference is a rejection.
        byte[] corrupted = HdlcFramer.Encode(frame);
        int payloadCenter = 8 + ((corrupted.Length - 16) / 2);
        corrupted[payloadCenter] ^= 1;

        AfskModem rejected = CreateModem(out AudioStream rejectedStream);
        rejected.Start();
        Feed(rejectedStream, corrupted);

        ModemStatistics? failure = rejected.Statistics;
        Assert.NotNull(failure);
        Assert.Equal(1, failure.FramesRejectedByFcs);
        Assert.Equal(0, failure.FramesDecoded);
    }

    private static void Feed(AudioStream stream, byte[] bits)
    {
        AfskModulator modulator = new(ModemProfiles.For(ModemMode.Bell202_1200));
        float[] signal = modulator.Modulate(bits, SampleRate.FromDevice(AudioStream.SampleRateHz));

        // A live capture always carries the squelch tail after the frame. The front end
        // delays the last bits by its window, so the trailing silence is what lets the
        // closing flag finish deciding.
        float[] trailingSilence = new float[AudioStream.SampleRateHz / 5];
        stream.Raise([.. signal, .. trailingSilence]);
    }

    private static AfskModem CreateModem(out AudioStream stream)
    {
        stream = new AudioStream();
        return new AfskModem(
            stream,
            Substitute.For<IAudioPlaybackService>(),
            Substitute.For<IPttService>(),
            new AfskSettings());
    }

    private static ModemStatistics CreateStatistics(long framesDecoded, long framesRejectedByFcs) => new(
        framesDecoded,
        framesRejectedByFcs,
        FrequencyOffset.From(12.5),
        0.01,
        0,
        SampleRate.FromDevice(AudioStream.SampleRateHz),
        1,
        0,
        true);

    private static PositionPacket CreatePositionPacket() => new()
    {
        Source = Source,
        Destination = Destination,
        Location = new Coordinate(38.5, -9.10),
        Symbol = new Symbol(SymbolTable.Primary, SymbolCode.NumberSign),
        Precision = 2
    };

    private static TestPortService.PortRuntime CreateRuntime(
        TempAppDatabase db,
        IPortSessionManager manager)
    {
        IDigipeaterService digipeater = Substitute.For<IDigipeaterService>();
        digipeater.GetDigipeatTargets(
            Arg.Any<AprsPacket>(),
            Arg.Any<Guid>(),
            Arg.Any<bool>(),
            Arg.Any<IReadOnlyList<PortInfo>>())
            .Returns([]);

        return TestPortService.CreateRuntime(
            db,
            manager,
            new TestPortService.PortServiceCollaborators
            {
                PacketStorageService = Substitute.For<IPacketStorageService>(),
                DigipeaterService = digipeater,
                KeepAliveService = Substitute.For<IKeepAliveService>()
            });
    }

    private static PortConfig CreateKissPort(Guid portId) => new()
    {
        Id = portId,
        Name = "Statistics",
        IsEnabled = false,
        IsRx = true,
        IsTx = true,
        TypeSettings = new KissSettings
        {
            Transport = new TcpKissTransportSettings { Host = "127.0.0.1", Port = 8002 }
        }
    };

    /// <summary>
    /// A modem whose statistics are whatever the test published, so the assertion is
    /// about the projection between the owner and the reader.
    /// </summary>
    private sealed class ScriptedTelemetryModem : IPortModem
    {
        public string TransportName => "Scripted";

        public ModemCapabilities Capabilities => ModemCapabilities.NoLocalDecoder;

        public ModemStatistics? Statistics { get; private set; }

        public event EventHandler<AprsPacket>? PacketReceived;

        public event EventHandler<Exception>? ReceiveError;

        public void Start()
        {
        }

        public Task StopAsync() => Task.CompletedTask;

        public Task SendAsync(AprsPacket packet, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void Publish(ModemStatistics statistics) => Statistics = statistics;

        public void RaisePacketReceived(AprsPacket packet) => PacketReceived?.Invoke(this, packet);

        public void RaiseReceiveError(Exception exception) => ReceiveError?.Invoke(this, exception);
    }

    private sealed class SingleModemFactory(IPortModem modem) : IModemFactory
    {
        public Task<IPortModem> CreateAsync(
            PortConfig port,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(modem);
    }

    /// <summary>
    /// A capture source a test drives directly, so the modem sees the exact blocks the
    /// test wants decoded.
    /// </summary>
    private sealed class AudioStream : IAudioStreamService
    {
        public const int SampleRateHz = 48000;

        public int SampleRate => SampleRateHz;

        public event EventHandler<float[]>? SamplesAvailable;

        public void StartCapture()
        {
        }

        public void StopCapture()
        {
        }

        public void Dispose()
        {
        }

        public void Raise(float[] samples) => SamplesAvailable?.Invoke(this, samples);
    }
}
