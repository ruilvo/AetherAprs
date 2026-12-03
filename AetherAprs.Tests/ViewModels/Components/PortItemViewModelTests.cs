// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Globalization;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Services.Ports;
using AetherAprs.ViewModels.Components;

using Xunit;

namespace AetherAprs.Tests.ViewModels.Components;

public sealed class PortItemViewModelTests : TestFixtureBase
{
    [Fact]
    public void Constructor_NullConfig_Throws() => Assert.Throws<ArgumentNullException>(() =>
        new PortItemViewModel(
            null!,
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask,
            _ => { },
            logger: null));

    [Fact]
    public void TypeName_MapsAprsIs()
    {
        PortItemViewModel vm = Create(new PortConfig { Name = "Port", TypeSettings = new AprsIsSettings() });
        Assert.Equal("APRS-IS", vm.TypeName);
    }

    [Fact]
    public void TypeName_MapsKiss()
    {
        PortItemViewModel vm = Create(new PortConfig { Name = "Port", TypeSettings = new KissSettings() });
        Assert.Equal("KISS", vm.TypeName);
    }

    [Fact]
    public void TypeName_MapsAfsk()
    {
        PortItemViewModel vm = Create(new PortConfig { Name = "Port", TypeSettings = new SoundcardSettings() });
        Assert.Equal("AFSK", vm.TypeName);
    }

    [Fact]
    public void TypeName_UnknownWhenNull()
    {
        PortItemViewModel vm = Create(new PortConfig { Name = "Port", TypeSettings = null });
        Assert.Equal("Unknown", vm.TypeName);
    }

    [Fact]
    public void StatusText_TracksThePublishedEnablement()
    {
        PortConfig config = new() { Name = "Port", IsEnabled = false };
        PortItemViewModel vm = Create(config);

        Assert.Equal(Localization.Strings.Get("Stopped"), vm.StatusText);

        // The card renders what the owner published; it does not decide the value.
        config.IsEnabled = true;
        vm.ApplyConfiguration(config);

        Assert.Equal(Localization.Strings.Get("Running"), vm.StatusText);
    }

    [Fact]
    public void StatusText_DistinguishesAConnectedPortFromOneWaitingToRetry()
    {
        PortConfig config = new() { Name = "Port", IsEnabled = true };
        PortItemViewModel vm = Create(config);

        vm.ApplySessionStatus(new PortSessionStatus(config.Id, PortSessionState.Connected));
        Assert.Equal(Localization.Strings.Get("PortStatusConnected"), vm.StatusText);
        Assert.Equal(0, vm.RetryCount);
        Assert.Null(vm.NextRetryUtc);

        DateTimeOffset nextRetry = DateTimeOffset.UtcNow.AddSeconds(30);
        vm.ApplySessionStatus(new PortSessionStatus(
            config.Id,
            PortSessionState.Stopped,
            RetryCount: 2,
            NextRetryUtc: nextRetry));

        // A port sitting in backoff must not read as connected.
        Assert.Equal(Localization.Strings.Format("PortStatusWaitingToRetry", 2), vm.StatusText);
        Assert.Equal(2, vm.RetryCount);
        Assert.Equal(nextRetry, vm.NextRetryUtc);
    }

    [Fact]
    public void StatusText_PrefersIntentWhenThePortIsDisabled()
    {
        PortConfig config = new() { Name = "Port", IsEnabled = false };
        PortItemViewModel vm = Create(config);
        vm.ApplySessionStatus(new PortSessionStatus(config.Id, PortSessionState.Connected));

        Assert.Equal(Localization.Strings.Get("Stopped"), vm.StatusText);
    }

    [Fact]
    public async Task ToggleEnabled_AsksTheOwnerForTheInverseAndRendersItsAnswer()
    {
        bool? requested = null;
        PortConfig config = new() { Name = "Port", IsEnabled = false };
        PortItemViewModel vm = new(
            config,
            (item, enable) =>
            {
                requested = enable;
                return Task.CompletedTask;
            },
            (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask,
            _ => { },
            logger: null);

        await vm.ToggleEnabledCommand.ExecuteAsync(null);

        // The command asks for the target value; it never mutates the projection
        // itself, so nothing can be saved that the owner did not accept.
        Assert.True(requested);
        Assert.False(vm.IsEnabled);

        // Once the owner publishes the change, the card reflects it.
        config.IsEnabled = true;
        vm.ApplyConfiguration(config);
        Assert.True(vm.IsEnabled);
    }

    [Fact]
    public async Task ToggleShowOnMap_AsksTheOwnerForTheInverseAndRendersItsAnswer()
    {
        bool? requested = null;
        PortConfig config = new() { Name = "Port", ShowOnMap = false };
        PortItemViewModel vm = new(
            config,
            (_, _) => Task.CompletedTask,
            (item, showOnMap) =>
            {
                requested = showOnMap;
                return Task.CompletedTask;
            },
            _ => Task.CompletedTask,
            _ => { },
            logger: null);

        await vm.ToggleShowOnMapCommand.ExecuteAsync(null);

        Assert.True(requested);
        Assert.False(vm.ShowOnMap);

        config.ShowOnMap = true;
        vm.ApplyConfiguration(config);
        Assert.True(vm.ShowOnMap);
    }

    [Fact]
    public async Task ToggleEnabled_WhenTheOwnerThrows_KeepsThePublishedValue()
    {
        PortConfig config = new() { Name = "Port", IsEnabled = true };
        PortItemViewModel vm = new(
            config,
            (_, _) => throw new InvalidOperationException("persistence failed"),
            (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask,
            _ => { },
            logger: null);

        // A failed save must not leave the card showing a value the database does
        // not hold: the projection stays on the accepted value.
        await vm.ToggleEnabledCommand.ExecuteAsync(null);

        Assert.True(vm.IsEnabled);
    }

    [Fact]
    public async Task DeleteAndEdit_InvokeCallbacks()
    {
        PortItemViewModel? deleted = null;
        PortItemViewModel? edited = null;
        PortItemViewModel vm = new(
            new PortConfig { Name = "Port" },
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            item => { deleted = item; return Task.CompletedTask; },
            item => edited = item,
            logger: null);

        await vm.DeleteCommand.ExecuteAsync(null);
        vm.EditCommand.Execute(null);

        Assert.Same(vm, deleted);
        Assert.Same(vm, edited);
    }

    [Fact]
    public void BuildConfig_ReturnsIndependentCopyOfThePublishedSnapshot()
    {
        PortConfig config = new() { Name = "Port", IsEnabled = true, ShowOnMap = true };
        PortItemViewModel vm = Create(config);

        PortConfig built = vm.BuildConfig();

        // The item holds a snapshot of service state; building an edit config
        // must not mutate it, and the returned copy must not alias it either.
        Assert.NotSame(config, built);
        Assert.Equal(config.Id, built.Id);
        Assert.True(built.IsEnabled);
        Assert.True(built.ShowOnMap);

        built.IsEnabled = false;
        Assert.True(vm.IsEnabled);
        Assert.True(config.IsEnabled);
    }

    [Fact]
    public void Constructor_DoesNotInvokeCallbacks()
    {
        // Regression: setting properties during construction used to fire the
        // toggle callbacks, which reloaded the ports list while it was being built.
        int toggleCount = 0;
        int mapToggleCount = 0;

        PortConfig config = new()
        {
            Name = "Port",
            IsEnabled = true,
            ShowOnMap = true
        };

        PortItemViewModel vm = new(
            config,
            (_, _) => { toggleCount++; return Task.CompletedTask; },
            (_, _) => { mapToggleCount++; return Task.CompletedTask; },
            _ => Task.CompletedTask,
            _ => { },
            logger: null);

        Assert.Equal(0, toggleCount);
        Assert.Equal(0, mapToggleCount);
        Assert.True(vm.IsEnabled);
        Assert.True(vm.ShowOnMap);
    }

    [Fact]
    public void ApplyConfiguration_ForAnotherPort_Throws()
    {
        PortItemViewModel vm = Create(new PortConfig { Name = "Port" });
        PortConfig other = new() { Name = "Other" };

        Assert.Throws<ArgumentException>(() => vm.ApplyConfiguration(other));
    }

    [Fact]
    public void StatusIndicators_AreMutuallyExclusive()
    {
        PortConfig config = new() { Name = "Port", IsEnabled = true };
        PortItemViewModel vm = Create(config);

        // An enabled port with no session yet is busy, not connected.
        Assert.False(vm.StatusIsStopped);
        Assert.True(vm.StatusIsBusy);
        Assert.False(vm.StatusIsConnected);
        Assert.False(vm.StatusIsDegraded);

        vm.ApplySessionStatus(new PortSessionStatus(config.Id, PortSessionState.Connected));
        Assert.True(vm.StatusIsConnected);
        Assert.False(vm.StatusIsBusy);
        Assert.False(vm.StatusIsDegraded);

        vm.ApplySessionStatus(new PortSessionStatus(config.Id, PortSessionState.Degraded, Error: "boom"));
        Assert.True(vm.StatusIsDegraded);
        Assert.False(vm.StatusIsConnected);
        Assert.False(vm.StatusIsBusy);
        Assert.False(vm.StatusIsStopped);

        // A disabled port is stopped and nothing else.
        config.IsEnabled = false;
        vm.ApplyConfiguration(config);
        Assert.True(vm.StatusIsStopped);
        Assert.False(vm.StatusIsConnected);
        Assert.False(vm.StatusIsBusy);
        Assert.False(vm.StatusIsDegraded);
    }

    [Fact]
    public void ErrorText_IsShownOnlyWhileThePortIsMeantToRun()
    {
        PortConfig config = new() { Name = "Port", IsEnabled = true };
        PortItemViewModel vm = Create(config);

        Assert.Null(vm.ErrorText);
        Assert.False(vm.HasError);

        vm.ApplySessionStatus(new PortSessionStatus(config.Id, PortSessionState.Degraded, Error: "TLS failed"));
        Assert.Equal(Localization.Strings.Format("ErrorPrefix", "TLS failed"), vm.ErrorText);
        Assert.True(vm.HasError);

        // Turning the port off hides the error: it is no longer a problem to fix.
        config.IsEnabled = false;
        vm.ApplyConfiguration(config);
        Assert.Null(vm.ErrorText);
        Assert.False(vm.HasError);
    }

    [Fact]
    public void ActivityText_ReportsLastReceiveAndTransmit()
    {
        PortConfig config = new() { Name = "Port", IsEnabled = true };
        PortItemViewModel vm = Create(config);

        Assert.Null(vm.ActivityText);
        Assert.False(vm.HasActivity);

        DateTimeOffset received = new(2026, 11, 28, 14, 44, 18, TimeSpan.Zero);
        DateTimeOffset transmitted = new(2026, 11, 28, 14, 45, 30, TimeSpan.Zero);
        vm.ApplySessionStatus(new PortSessionStatus(
            config.Id,
            PortSessionState.Connected,
            LastReceiveUtc: received,
            LastTransmitUtc: transmitted));

        string expectedReceive = received.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        string expectedTransmit = transmitted.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);

        Assert.True(vm.HasActivity);
        Assert.Contains(Localization.Strings.Format("PortLastReceive", expectedReceive), vm.ActivityText);
        Assert.Contains(Localization.Strings.Format("PortLastTransmit", expectedTransmit), vm.ActivityText);
    }

    [Fact]
    public void StatisticsSection_IsHiddenUntilTheModemPublishesASnapshot()
    {
        PortItemViewModel vm = Create(new PortConfig { Name = "AFSK", TypeSettings = new SoundcardSettings() });

        Assert.False(vm.HasStatistics);
        Assert.Null(vm.StatisticsDecodedText);

        vm.ApplyStatistics(CreateStatistics());

        Assert.True(vm.HasStatistics);
    }

    [Fact]
    public void StatisticsSection_RendersEveryRowFromTheSnapshot()
    {
        PortItemViewModel vm = Create(new PortConfig { Name = "AFSK", TypeSettings = new SoundcardSettings() });

        vm.ApplyStatistics(CreateStatistics());

        Assert.Equal(
            Localization.Strings.Format("PortStatisticsFramesDecoded", "3"),
            vm.StatisticsDecodedText);
        Assert.Equal(
            Localization.Strings.Format("PortStatisticsFramesRejected", "1"),
            vm.StatisticsRejectedText);
        Assert.Equal(
            Localization.Strings.Format(
                "PortStatisticsCarrierOffset",
                (-12.5).ToString("0.0", CultureInfo.CurrentCulture),
                Localization.Strings.Get("PortStatisticsTuningLocked")),
            vm.StatisticsOffsetText);
        Assert.Equal(
            Localization.Strings.Format(
                "PortStatisticsTimingError",
                0.05.ToString("0.00", CultureInfo.CurrentCulture)),
            vm.StatisticsTimingText);
        Assert.Equal(
            Localization.Strings.Format(
                "PortStatisticsSampleRate",
                AetherAprs.Models.Quantities.SampleRate.CdAudio.Value.ToString(CultureInfo.CurrentCulture)),
            vm.StatisticsRateText);
    }

    private static AetherAprs.Modems.ModemStatistics CreateStatistics() => new(
        framesDecoded: 3,
        framesRejectedByFcs: 1,
        estimatedCarrierOffset: AetherAprs.Models.Quantities.FrequencyOffset.From(-12.5),
        timingError: 0.05,
        droppedSampleBlocks: 0,
        negotiatedSampleRate: AetherAprs.Models.Quantities.SampleRate.CdAudio,
        channelCount: 1,
        fx25CorrectedBytes: 0,
        tuningLocked: true);

    private static PortItemViewModel Create(PortConfig config) =>
        new(
            config,
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask,
            _ => { },
            logger: null);
}
