// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Tests.Helpers;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Services.Ports;

public sealed class PortServiceAfskStartTests
{
    [Fact]
    public async Task SetPortEnabledAsync_EnablingAfskPort_OpensThePortsCaptureSession()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        PortConfig port = new()
        {
            Id = portId,
            Name = "AFSK",
            IsEnabled = false,
            IsTx = false, // Slice A is receive-only
            TypeSettings = new SoundcardSettings()
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IAudioSessionFactory sessionFactory = CreateSessionFactory(out _);
        PortService service = await CreateAndInitializeServiceAsync(db, sessionFactory);

        // Act
        await service.SetPortEnabledAsync(portId, true);

        // Assert
        await sessionFactory.Received(1).OpenCaptureAsync(
            Arg.Any<AudioDeviceSelection>(),
            Arg.Any<CancellationToken>());
        Assert.True(service.Ports.Single(p => p.Id == portId).IsEnabled);

        // Cleanup
        await service.SetPortEnabledAsync(portId, false);
    }

    [Fact]
    public async Task SetPortEnabledAsync_DisablingAfskPort_ClosesTheSessionItOpened()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        PortConfig port = new()
        {
            Id = portId,
            Name = "AFSK",
            IsEnabled = false,
            IsTx = false,
            TypeSettings = new SoundcardSettings()
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IAudioSessionFactory sessionFactory = CreateSessionFactory(out ScriptedAudioCaptureSession capture);
        PortService service = await CreateAndInitializeServiceAsync(db, sessionFactory);

        // Start the port first so an active session exists.
        await service.SetPortEnabledAsync(portId, true);

        // Act
        await service.SetPortEnabledAsync(portId, false);

        // Assert
        Assert.Equal(1, capture.DisposeCount);
        Assert.False(service.Ports.Single(p => p.Id == portId).IsEnabled);
    }

    [Fact]
    public async Task InitializeAsync_AfskPort_RoundTripsTypeSettings()
    {
        // Arrange
        Guid portId = Guid.NewGuid();
        PortConfig port = new()
        {
            Id = portId,
            Name = "AFSK",
            TypeSettings = new SoundcardSettings()
        };
        using TempAppDatabase db = TempAppDatabase.Create(port);
        IAudioSessionFactory sessionFactory = CreateSessionFactory(out _);

        // Act
        PortService service = await CreateAndInitializeServiceAsync(db, sessionFactory);

        // Assert - the AFSK type settings survive the DB round-trip.
        PortConfig persisted = Assert.Single(service.Ports);
        Assert.IsType<SoundcardSettings>(persisted.TypeSettings);
    }

    /// <summary>
    /// A session factory whose sessions a test can inspect, so the assertion is about
    /// the ownership the port took rather than about a device.
    /// </summary>
    private static IAudioSessionFactory CreateSessionFactory(out ScriptedAudioCaptureSession capture)
    {
        capture = new ScriptedAudioCaptureSession();
        IAudioSessionFactory factory = Substitute.For<IAudioSessionFactory>();

        factory.OpenCaptureAsync(Arg.Any<AudioDeviceSelection>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IAudioCaptureSession>(capture));
        factory.OpenPlaybackAsync(Arg.Any<AudioDeviceSelection>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IAudioPlaybackSession>(new RecordingAudioPlaybackSession()));

        return factory;
    }

    private static PortService CreateService(TempAppDatabase db, IAudioSessionFactory sessionFactory)
    {
        IPacketStorageService mockPacketStorage = Substitute.For<IPacketStorageService>();
        IKeepAliveService mockKeepAliveService = Substitute.For<IKeepAliveService>();
        IDigipeaterService mockDigipeater = Substitute.For<IDigipeaterService>();
        mockDigipeater.GetDigipeatTargets(
            Arg.Any<AprsPacket>(),
            Arg.Any<Guid>(),
            Arg.Any<bool>(),
            Arg.Any<System.Collections.Generic.IReadOnlyList<PortInfo>>())
            .Returns([]);

        return TestPortService.Create(
            db,
            TestSessionManager.Create(TestModemFactory.Create(audioSessionFactory: sessionFactory)),
            new TestPortService.PortServiceCollaborators
            {
                PacketStorageService = mockPacketStorage,
                DigipeaterService = mockDigipeater,
                KeepAliveService = mockKeepAliveService
            });
    }

    private static async Task<PortService> CreateAndInitializeServiceAsync(
        TempAppDatabase db,
        IAudioSessionFactory sessionFactory)
    {
        PortService service = CreateService(db, sessionFactory);
        await service.InitializeAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return service;
    }
}
