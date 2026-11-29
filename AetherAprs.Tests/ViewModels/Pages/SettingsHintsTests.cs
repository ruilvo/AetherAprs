// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Globalization;

using AetherAprs.Configuration.Settings;
using AetherAprs.ViewModels;
using AetherAprs.ViewModels.Pages;

using Xunit;

namespace AetherAprs.Tests.ViewModels.Pages;

public sealed class SettingsHintsTests
{
    [Fact]
    public void EveryHintAdvertisesTheDefaultTheSettingsRecordUses()
    {
        AprsSettings defaults = new();
        SettingsHints hints = new();

        Assert.Equal(Format(defaults.CustomDisplayTimeRangeHours), hints.CustomDisplayTimeRangeHours);
        Assert.Equal(Format(defaults.PacketRetentionDays), hints.PacketRetentionDays);
        Assert.Equal(Format(defaults.PacketRetentionMaxRows), hints.PacketRetentionMaxRows);
        Assert.Equal(Format(defaults.MessageMaxRetries), hints.MessageMaxRetries);
        Assert.Equal(Format(defaults.MessageRetryTimeoutSeconds), hints.MessageRetryTimeoutSeconds);
        Assert.Equal(Format(defaults.MessageExpiryMinutes), hints.MessageExpiryMinutes);
    }

    [Fact]
    public void RetryHintIsTheStoredDefault_NotTheValueTheEditorUsedToShow()
    {
        // The field used to advertise 5 while the stored default was 3, so pressing
        // enter on an empty box changed the setting.
        Assert.Equal("3", new SettingsHints().MessageMaxRetries);
    }

    private static string Format(int value) => value.ToString(CultureInfo.CurrentCulture);
}

public sealed class RootTabsTests
{
    [Fact]
    public void EveryRootTabResolvesBothWays()
    {
        Type[] tabs =
        [
            typeof(HomeViewModel),
            typeof(MessagesViewModel),
            typeof(PacketsViewModel),
            typeof(PortsViewModel),
            typeof(SettingsViewModel)
        ];

        for (int index = 0; index < tabs.Length; index++)
        {
            Assert.Same(tabs[index], RootTabs.FromIndex(index));
            Assert.Equal(index, RootTabs.IndexOf(tabs[index]));
            Assert.True(RootTabs.Contains(tabs[index]));
        }
    }

    [Fact]
    public void AnOverlayPageIsNotARootTab()
    {
        Assert.Null(RootTabs.FromIndex(-1));
        Assert.Null(RootTabs.FromIndex(5));
        Assert.False(RootTabs.Contains(typeof(OverlayStubPageViewModel)));
        Assert.Equal(-1, RootTabs.IndexOf(typeof(OverlayStubPageViewModel)));
    }

    private sealed class OverlayStubPageViewModel : ViewModelBase;
}
