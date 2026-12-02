// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Services.Audio;

using Xunit;

namespace AetherAprs.Tests.Services.Audio;

public class AudioDeviceLeaseRegistryTests
{
    private static readonly AudioDeviceId Device = AudioDeviceId.FromPlatform("mic-1");

    [Fact]
    public void TwoPortsOneDevice_TheSecondIsRefused()
    {
        AudioDeviceLeaseRegistry registry = new();
        Guid firstPort = Guid.NewGuid();
        Guid secondPort = Guid.NewGuid();

        Assert.True(registry.TryAcquire(Device, firstPort, out IAudioDeviceLease? granted));
        Assert.False(registry.TryAcquire(Device, secondPort, out IAudioDeviceLease? refused));

        // The refusal is a domain result, and the holder is named so the operator can
        // be told which port is using the device.
        Assert.Null(refused);
        IAudioDeviceLease holder = Assert.IsAssignableFrom<IAudioDeviceLease>(registry.FindHolder(Device));
        Assert.Equal(firstPort, holder.PortId);
        Assert.Equal(Device, holder.Device);

        granted!.Dispose();
    }

    [Fact]
    public void AfterRelease_AnotherPortCanAcquire()
    {
        AudioDeviceLeaseRegistry registry = new();
        Guid firstPort = Guid.NewGuid();
        Guid secondPort = Guid.NewGuid();

        Assert.True(registry.TryAcquire(Device, firstPort, out IAudioDeviceLease? granted));
        granted!.Dispose();

        Assert.Null(registry.FindHolder(Device));
        Assert.True(registry.TryAcquire(Device, secondPort, out IAudioDeviceLease? second));
        Assert.Equal(secondPort, registry.FindHolder(Device)!.PortId);

        second!.Dispose();
    }

    [Fact]
    public void DisposingTwice_ReleasesOnce()
    {
        AudioDeviceLeaseRegistry registry = new();
        Guid firstPort = Guid.NewGuid();
        Guid secondPort = Guid.NewGuid();

        Assert.True(registry.TryAcquire(Device, firstPort, out IAudioDeviceLease? granted));
        granted!.Dispose();
        Assert.True(registry.TryAcquire(Device, secondPort, out IAudioDeviceLease? second));

        // A second dispose of the first port's lease must not release the device the
        // registry has already granted to someone else.
        granted.Dispose();

        Assert.Equal(secondPort, registry.FindHolder(Device)!.PortId);

        second!.Dispose();
    }
}
