// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading.Tasks;

using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Platform;

using Xunit;

namespace AetherAprs.Tests.Services.Audio;

public class AudioSessionFactoryTests
{
    [Fact]
    public async Task AClosedSession_CanBeDisposedTwice()
    {
        NoOpAudioSessionFactory factory = new();

        IAudioCaptureSession capture = await factory.OpenCaptureAsync(
            AudioDeviceSelection.Default,
            TestContext.Current.CancellationToken);

        await capture.DisposeAsync();
        await capture.DisposeAsync();
    }

    [Fact]
    public async Task OpeningAnUnknownDevice_FailsWithASpecificError()
    {
        NoOpAudioSessionFactory factory = new();
        AudioDeviceId device = AudioDeviceId.FromPlatform("usb-42");
        AudioDeviceSelection selection = new(device, SampleRate.CdAudio);

        AudioDeviceUnavailableException exception = await Assert.ThrowsAsync<AudioDeviceUnavailableException>(
            () => factory.OpenCaptureAsync(selection, TestContext.Current.CancellationToken));

        Assert.Equal(device, exception.Device);
        Assert.Contains(device.Value, exception.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task APlaybackSession_IsTheMirrorOfCapture()
    {
        NoOpAudioSessionFactory factory = new();

        IAudioPlaybackSession playback = await factory.OpenPlaybackAsync(
            AudioDeviceSelection.Default,
            TestContext.Current.CancellationToken);

        Assert.Equal(SampleRate.CdAudioHertz, playback.SampleRate.Value);
        Assert.Equal(1, playback.ChannelCount);
        await playback.DisposeAsync();
        await playback.DisposeAsync();
    }
}
