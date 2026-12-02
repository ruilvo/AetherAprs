// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Factories;
using AetherAprs.Models;
using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Platform;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace AetherAprs.Tests.Services.Audio;

public class AudioDeviceCatalogTests
{
    [Fact]
    public void TheCatalog_ResolvesThroughTheContainer()
    {
        IServiceProvider provider = ServiceProviderFactory.CreateServiceProvider(
            new AppDataDirProviderService(),
            _ => { },
            _ => { });

        Assert.IsType<NoOpAudioDeviceCatalog>(provider.GetRequiredService<IAudioDeviceCatalog>());
    }

    [Fact]
    public void TheNoOpCatalog_ReportsNoDevices()
    {
        NoOpAudioDeviceCatalog catalog = new();

        Assert.Empty(catalog.GetDevices(AudioDeviceDirection.Input));
        Assert.Empty(catalog.GetDevices(AudioDeviceDirection.Output));
    }

    [Fact]
    public void ADescriptor_ReportsItsDirectionAndNativeRate()
    {
        AudioDeviceDescriptor descriptor = new(
            AudioDeviceId.FromPlatform("mic-1"),
            "Built-in microphone",
            AudioDeviceDirection.Input,
            SampleRate.CdAudio,
            channelCount: 1,
            isDefault: true);

        Assert.Equal(AudioDeviceDirection.Input, descriptor.Direction);
        Assert.Equal(SampleRate.CdAudioHertz, descriptor.NativeSampleRate.Value);
        Assert.Equal(1, descriptor.ChannelCount);
        Assert.True(descriptor.IsDefault);
    }

    [Fact]
    public void AnAudioDeviceId_CannotBeBuiltFromAnEmptyPlatformId()
    {
        Assert.False(AudioDeviceId.TryCreate(" ", out _));
        Assert.False(AudioDeviceId.TryCreate(null, out _));
        Assert.Throws<System.ArgumentException>(() => AudioDeviceId.FromPlatform(string.Empty));
    }
}
