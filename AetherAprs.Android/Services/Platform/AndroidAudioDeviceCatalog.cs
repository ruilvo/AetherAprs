// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;

using AetherAprs.Services.Audio;

using Android.Content;
using Android.Media;

using SampleRateValue = AetherAprs.Models.Quantities.SampleRate;

namespace AetherAprs.Android.Services.Platform;

/// <summary>
/// Android implementation of <see cref="IAudioDeviceCatalog"/>: it enumerates the
/// devices <see cref="AudioManager"/> reports, so a USB interface, a wired headset
/// and the built-in microphone are all selectable without a bespoke audio stack
/// (ADR-0010).
/// </summary>
public sealed class AndroidAudioDeviceCatalog : IAudioDeviceCatalog
{
    private readonly AudioManager _audioManager = (AudioManager)global::Android.App.Application.Context
            .GetSystemService(Context.AudioService)!;

    /// <inheritdoc/>
    /// <remarks>
    /// A device that reports no sample rate or no channel count is skipped: the
    /// descriptor's contract is that both are facts, and inventing one would make
    /// the port settings claim something the device never said.
    /// </remarks>
    public IReadOnlyList<AudioDeviceDescriptor> GetDevices(AudioDeviceDirection direction)
    {
        GetDevicesTargets target = direction switch
        {
            AudioDeviceDirection.Input => GetDevicesTargets.Inputs,
            AudioDeviceDirection.Output => GetDevicesTargets.Outputs,
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Unknown audio direction."),
        };

        int defaultDeviceId = ResolveDefaultDeviceId(direction);
        List<AudioDeviceDescriptor> devices = [];

        foreach (AudioDeviceInfo device in _audioManager.GetDevices(target) ?? [])
        {
            if (!SampleRateValue.TryCreate(HighestSampleRate(device), out SampleRateValue sampleRate))
            {
                continue;
            }

            int channelCount = HighestChannelCount(device);
            if (channelCount <= 0)
            {
                continue;
            }

            devices.Add(new AudioDeviceDescriptor(
                ToId(device),
                ResolveLabel(device),
                direction,
                sampleRate,
                channelCount,
                device.Id == defaultDeviceId));
        }

        return devices;
    }

    /// <inheritdoc/>
    public AudioDeviceDescriptor? Find(AudioDeviceId id)
    {
        foreach (AudioDeviceDirection direction in (ReadOnlySpan<AudioDeviceDirection>)
                 [AudioDeviceDirection.Input, AudioDeviceDirection.Output])
        {
            foreach (AudioDeviceDescriptor device in GetDevices(direction))
            {
                if (device.Id == id)
                {
                    return device;
                }
            }
        }

        return null;
    }

    private static AudioDeviceId ToId(AudioDeviceInfo device) =>
        AudioDeviceId.FromPlatform(device.Id.ToString(CultureInfo.InvariantCulture));

    private static string ResolveLabel(AudioDeviceInfo device)
    {
        // ProductName is what the manufacturer reports; it is empty for some
        // built-in devices, so the device type is the readable fallback.
        char[]? productName = device.ProductName?.ToCharArray();
        string label = productName is null ? string.Empty : new string(productName).Trim();
        return label.Length > 0 ? label : device.Type.ToString();
    }

    private static int HighestSampleRate(AudioDeviceInfo device)
    {
        int highest = 0;
        foreach (int rate in device.GetSampleRates() ?? [])
        {
            highest = Math.Max(highest, rate);
        }

        return highest;
    }

    private static int HighestChannelCount(AudioDeviceInfo device)
    {
        int highest = 0;
        foreach (int count in device.GetChannelCounts() ?? [])
        {
            highest = Math.Max(highest, count);
        }

        return highest;
    }

    /// <summary>
    /// Names the device Android currently routes to, so the settings page can mark
    /// it. A platform that reports none leaves every device non-default rather
    /// than nominating one the operator did not choose.
    /// </summary>
    private int ResolveDefaultDeviceId(AudioDeviceDirection direction)
    {
#pragma warning disable CA1422 // CommunicationDevice is the API-31 replacement for the deprecated default-device getters.
        AudioDeviceInfo? communicationDevice = _audioManager.CommunicationDevice;
#pragma warning restore CA1422

        if (communicationDevice is null)
        {
            return -1;
        }

        bool matchesDirection = direction switch
        {
            AudioDeviceDirection.Input => communicationDevice.IsSource,
            AudioDeviceDirection.Output => communicationDevice.IsSink,
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Unknown audio direction."),
        };

        return matchesDirection ? communicationDevice.Id : -1;
    }
}
