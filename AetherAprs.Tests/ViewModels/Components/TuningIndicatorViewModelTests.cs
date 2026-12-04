// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Services.Ports;
using AetherAprs.ViewModels.Components;

using Avalonia.Controls;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.ViewModels.Components;

/// <summary>
/// The tuning indicator renders the carrier offset and the mark/space crosshair from the
/// statistics the modem published, and shows zero when there is nothing running (ADR-0016).
/// </summary>
public sealed class TuningIndicatorViewModelTests
{
    [Fact]
    public void AnOffsetFromTheTelemetry_IsShownWithoutRoundingError()
    {
        // 10 Hz in, 10 Hz shown: the readout is the estimator's number, not a coarser grid.
        Guid portId = Guid.NewGuid();
        IRuntimePortTelemetry telemetry = Substitute.For<IRuntimePortTelemetry>();
        telemetry.GetStatistics(portId).Returns(Statistics(offsetHertz: 10.0, timingError: 0.0, locked: true));

        TuningIndicatorViewModel viewModel = new(telemetry, portId);
        viewModel.Refresh();

        Assert.True(viewModel.HasSession);
        Assert.Contains("10.0", viewModel.OffsetText, StringComparison.Ordinal);
    }

    [Fact]
    public void NoSession_ShowsZeroAndIsDisabled()
    {
        // A port with no running decoder has no statistics, so the indicator must show zero
        // for that port rather than the last value a previous session published.
        Guid portId = Guid.NewGuid();
        IRuntimePortTelemetry telemetry = Substitute.For<IRuntimePortTelemetry>();
        telemetry.GetStatistics(portId).Returns((ModemStatistics?)null);

        TuningIndicatorViewModel viewModel = new(telemetry, portId);
        viewModel.Refresh();

        Assert.False(viewModel.HasSession);
        Assert.Equal(0.0, viewModel.HorizontalPosition);
        Assert.Equal(0.0, viewModel.VerticalPosition);
        Assert.Contains("0.0", viewModel.OffsetText, StringComparison.Ordinal);

        // A different, live port must not leak its value into this one.
        Guid otherPortId = Guid.NewGuid();
        telemetry.GetStatistics(otherPortId).Returns(Statistics(offsetHertz: 80.0, timingError: 0.1, locked: true));
        TuningIndicatorViewModel other = new(telemetry, otherPortId);
        other.Refresh();
        viewModel.Refresh();

        Assert.Equal(0.0, viewModel.HorizontalPosition);
    }

    [Fact]
    public void TheCrosshairIsPositionedFromTheSignedOffsetAndTiming()
    {
        Guid portId = Guid.NewGuid();
        IRuntimePortTelemetry telemetry = Substitute.For<IRuntimePortTelemetry>();
        telemetry.GetStatistics(portId).Returns(Statistics(offsetHertz: -80.0, timingError: 0.25, locked: true));

        TuningIndicatorViewModel viewModel = new(telemetry, portId);
        viewModel.Refresh();

        // −80 Hz of the 160 Hz half-range is midway left; 0.25 bit of the 0.5 bit half-range
        // is midway down.
        Assert.Equal(-0.5, viewModel.HorizontalPosition, 3);
        Assert.Equal(0.5, viewModel.VerticalPosition, 3);
    }

    [Fact]
    public void ViewLocatorResolvesTheComponent()
    {
        ViewLocator locator = new();

        Control? view = locator.Build(new TuningIndicatorViewModel(
            Substitute.For<IRuntimePortTelemetry>(),
            Guid.NewGuid()));

        Assert.IsType<AetherAprs.Views.Components.TuningIndicatorComponent>(view);
    }

    private static ModemStatistics Statistics(double offsetHertz, double timingError, bool locked) => new(
        framesDecoded: 0,
        framesRejectedByFcs: 0,
        FrequencyOffset.From(offsetHertz),
        timingError,
        droppedSampleBlocks: 0,
        SampleRate.FromDevice(48000),
        channelCount: 1,
        fx25CorrectedBytes: 0,
        tuningLocked: locked);
}
