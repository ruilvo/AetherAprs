// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Configuration;
using AetherAprs.Configuration.Settings;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Ports;
using AetherAprs.Services.UI;
using AetherAprs.Tests.Helpers;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Services.UI;

public sealed class PacketViewFilterServiceTests
{
    [Fact]
    public void GetCutoffTime_UsesDisplayTimeRange_WhenLoadHistoryOnStartupEnabled()
    {
        IConfigurationService configuration = Substitute.For<IConfigurationService>();
        AppSettings settings = new()
        {
            Aprs = new AprsSettings
            {
                DisplayTimeRange = PacketDisplayTimeRange.LastWeek,
                LoadHistoryOnStartup = true,
            },
        };
        configuration.Current.Returns(settings);

        using PacketViewFilterService service = new(configuration, Substitute.For<IPortService>(), TimeProvider.System);

        DateTimeOffset? cutoff = service.GetCutoffTime();

        Assert.NotNull(cutoff);
        Assert.InRange(cutoff!.Value, DateTimeOffset.UtcNow.AddDays(-7).AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(-7).AddMinutes(1));
    }

    [Fact]
    public void GetCutoffTime_ReturnsNull_WhenTimeRangeIsAllAndHistoryEnabled()
    {
        IConfigurationService configuration = Substitute.For<IConfigurationService>();
        AppSettings settings = new()
        {
            Aprs = new AprsSettings
            {
                DisplayTimeRange = PacketDisplayTimeRange.All,
                LoadHistoryOnStartup = true,
            },
        };
        configuration.Current.Returns(settings);

        using PacketViewFilterService service = new(configuration, Substitute.For<IPortService>(), TimeProvider.System);

        Assert.Null(service.GetCutoffTime());
    }

    [Fact]
    public void GetCutoffTime_MeasuresTheSessionFromTheInjectedClock()
    {
        IConfigurationService configuration = Substitute.For<IConfigurationService>();
        configuration.Current.Returns(new AppSettings
        {
            Aprs = new AprsSettings
            {
                DisplayTimeRange = PacketDisplayTimeRange.All,
                LoadHistoryOnStartup = false,
            },
        });
        TestClock clock = new();
        DateTimeOffset startedAt = clock.UtcNow;

        using PacketViewFilterService service = new(configuration, Substitute.For<IPortService>(), clock);

        Assert.Equal(startedAt, service.GetCutoffTime());

        clock.Advance(TimeSpan.FromMinutes(5));

        // The floor is the instant the session started, not "five minutes ago", so it
        // must not drift with the clock while the application stays open.
        Assert.Equal(startedAt, service.GetCutoffTime());
    }

    [Fact]
    public void GetCutoffTime_ReturnsSessionStart_WhenLoadHistoryOnStartupDisabled()
    {
        IConfigurationService configuration = Substitute.For<IConfigurationService>();
        AppSettings settings = new()
        {
            Aprs = new AprsSettings
            {
                DisplayTimeRange = PacketDisplayTimeRange.All,
                LoadHistoryOnStartup = false,
            },
        };
        configuration.Current.Returns(settings);

        DateTimeOffset before = DateTimeOffset.UtcNow;
        using PacketViewFilterService service = new(configuration, Substitute.For<IPortService>(), TimeProvider.System);
        DateTimeOffset? cutoff = service.GetCutoffTime();

        Assert.NotNull(cutoff);
        Assert.InRange(cutoff!.Value, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
    }

    [Fact]
    public void GetCutoffTime_ReturnsSessionStart_WhenSessionStartIsMoreRecentThanRange()
    {
        IConfigurationService configuration = Substitute.For<IConfigurationService>();
        AppSettings settings = new()
        {
            Aprs = new AprsSettings
            {
                DisplayTimeRange = PacketDisplayTimeRange.LastMonth,
                LoadHistoryOnStartup = false,
            },
        };
        configuration.Current.Returns(settings);

        DateTimeOffset before = DateTimeOffset.UtcNow;
        using PacketViewFilterService service = new(configuration, Substitute.For<IPortService>(), TimeProvider.System);
        DateTimeOffset? cutoff = service.GetCutoffTime();

        Assert.NotNull(cutoff);
        Assert.InRange(cutoff!.Value, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
    }

    [Fact]
    public void GetVisiblePortIds_ReturnsOnlyPortsShownOnMap()
    {
        Guid portA = Guid.NewGuid();
        Guid portB = Guid.NewGuid();

        IPortService portService = Substitute.For<IPortService>();
        portService.Ports.Returns(
        [
            new PortConfig { Id = portA, ShowOnMap = true },
            new PortConfig { Id = portB, ShowOnMap = false }
        ]);

        using PacketViewFilterService service = new(
            Substitute.For<IConfigurationService>(),
            portService,
            TimeProvider.System);

        HashSet<Guid> visible = service.GetVisiblePortIds();

        Assert.Contains(portA, visible);
        Assert.DoesNotContain(portB, visible);
    }

    [Fact]
    public void SettingsChanged_RaisesFiltersChanged()
    {
        IConfigurationService configuration = Substitute.For<IConfigurationService>();
        configuration.Current.Returns(new AppSettings());
        using PacketViewFilterService service = new(configuration, Substitute.For<IPortService>(), TimeProvider.System);

        int raised = 0;
        service.FiltersChanged += (_, _) => raised++;

        configuration.SettingsChanged += Raise.Event<EventHandler>(configuration, EventArgs.Empty);

        Assert.Equal(1, raised);
    }

    [Fact]
    public void PortsChanged_RaisesFiltersChanged()
    {
        IPortService portService = Substitute.For<IPortService>();
        using PacketViewFilterService service = new(Substitute.For<IConfigurationService>(), portService, TimeProvider.System);

        int raised = 0;
        service.FiltersChanged += (_, _) => raised++;

        portService.PortsChanged += Raise.Event<EventHandler>(portService, EventArgs.Empty);

        Assert.Equal(1, raised);
    }

    [Fact]
    public void Dispose_UnsubscribesFromSources()
    {
        IConfigurationService configuration = Substitute.For<IConfigurationService>();
        IPortService portService = Substitute.For<IPortService>();
        PacketViewFilterService service = new(configuration, portService, TimeProvider.System);

        int raised = 0;
        service.FiltersChanged += (_, _) => raised++;

        service.Dispose();
        configuration.SettingsChanged += Raise.Event<EventHandler>(configuration, EventArgs.Empty);
        portService.PortsChanged += Raise.Event<EventHandler>(portService, EventArgs.Empty);

        Assert.Equal(0, raised);
    }
}
