// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Globalization;

using AetherAprs.Localization;
using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Services.Ports;

using CommunityToolkit.Mvvm.ComponentModel;

namespace AetherAprs.ViewModels.Components;

/// <summary>
/// The tuning aid for a soundcard port (ADR-0016): the measured carrier offset as a
/// signed number, and a two-axis mark/space indicator whose crosshair position says
/// which way to turn the dial without the operator reading the number.
/// </summary>
/// <remarks>
/// <para>
/// The view model owns no DSP. Every value it renders already exists on the
/// <see cref="ModemStatistics"/> the modem published; it reads that snapshot through
/// <see cref="IRuntimePortTelemetry"/> and formats it. A missing snapshot means the
/// port has no running decoder, and the component shows zero and disables itself
/// rather than keeping a stale number from the previous session.
/// </para>
/// <para>
/// It names no Avalonia type: the render lives in
/// <see cref="Views.Components.TuningIndicatorComponent"/> and the
/// dependency-direction rule applies unchanged.
/// </para>
/// </remarks>
public sealed class TuningIndicatorViewModel : ViewModelBase
{
    /// <summary>
    /// The widest offset the crosshair can show, in hertz. It matches the profile bound the
    /// estimator reports so the crosshair's ends are where the reading stops being trustworthy.
    /// </summary>
    private const double CrosshairRangeHertz = 160.0;

    /// <summary>
    /// The widest timing error the vertical axis shows, in bit periods. A decision taken a
    /// whole half bit off the eye is already a wrong bit, so the axis is clipped there.
    /// </summary>
    private const double CrosshairTimingRangeBits = 0.5;

    private readonly IRuntimePortTelemetry _telemetry;
    private readonly Guid _portId;

    /// <summary>
    /// Initializes a new instance of <see cref="TuningIndicatorViewModel"/>.
    /// </summary>
    /// <param name="telemetry">The telemetry surface the statistics are read from.</param>
    /// <param name="portId">The port whose modem statistics this indicator renders.</param>
    /// <exception cref="ArgumentNullException"><paramref name="telemetry"/> is null.</exception>
    public TuningIndicatorViewModel(IRuntimePortTelemetry telemetry, Guid portId)
    {
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _portId = portId;
    }

    /// <summary>
    /// Gets a value indicating whether a running modem published statistics for the port.
    /// When it is false the indicator shows zero and is disabled.
    /// </summary>
    public bool HasSession => Statistics() is not null;

    /// <summary>
    /// Gets the measured carrier offset, with a sign and one decimal place, and its unit.
    /// Ten hertz in is shown as ten hertz: the number is not re-derived or rounded to a
    /// coarser grid than the estimator produces.
    /// </summary>
    public string OffsetText
    {
        get
        {
            ModemStatistics? statistics = Statistics();
            double offset = statistics?.EstimatedCarrierOffset.Value ?? 0.0;
            return string.Create(
                CultureInfo.CurrentCulture,
                $"{(offset >= 0.0 ? "+" : "−")}{Math.Abs(offset):0.0} Hz");
        }
    }

    /// <summary>
    /// Gets a localized statement of the tuning state, doubling as the accessible
    /// alternative for the crosshair: decoding cleanly, decoding with corrections, or not
    /// locked.
    /// </summary>
    public string StatusText
    {
        get
        {
            if (Statistics() is not { } statistics)
            {
                return Strings.Get("TuningIndicatorNoSession");
            }

            if (statistics.Fx25CorrectedBytes > 0)
            {
                return Strings.Get("TuningIndicatorCorrected");
            }

            return Strings.Get(statistics.TuningLocked
                ? "TuningIndicatorLocked"
                : "TuningIndicatorUnlocked");
        }
    }

    /// <summary>
    /// Gets the crosshair's horizontal position, in the range −1 to 1: the signed offset
    /// across the indicator, positive to the right.
    /// </summary>
    public double HorizontalPosition => Math.Clamp(
        (Statistics()?.EstimatedCarrierOffset.Value ?? 0.0) / CrosshairRangeHertz,
        -1.0,
        1.0);

    /// <summary>
    /// Gets the crosshair's vertical position, in the range −1 to 1: the symbol timing
    /// error with centred being zero.
    /// </summary>
    public double VerticalPosition => Math.Clamp(
        (Statistics()?.TimingError ?? 0.0) / CrosshairTimingRangeBits,
        -1.0,
        1.0);

    /// <summary>
    /// Re-reads the port's statistics and refreshes everything the indicator renders. The
    /// component calls this on its update tick; a session that ended leaves zero, not the
    /// last value it published.
    /// </summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(HasSession));
        OnPropertyChanged(nameof(OffsetText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HorizontalPosition));
        OnPropertyChanged(nameof(VerticalPosition));
    }

    private ModemStatistics? Statistics() => _telemetry.GetStatistics(_portId);
}
