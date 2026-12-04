// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Modems;
using AetherAprs.Services.Ports;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

namespace AetherAprs.ViewModels.Components;

/// <summary>
/// One port card. It renders a projection of the persisted configuration and the
/// runtime session status; it never owns either.
/// </summary>
/// <remarks>
/// <para>
/// Enabling a port and marking it on the map are commands, not property writes. A
/// two-way binding into <c>IsEnabled</c> made the setter the write path, so the view
/// had to fire a background task from a property change and swallow its failure by
/// inverting the value again. That inversion could not tell "the save failed" from
/// "someone else changed the port", and it left the card showing a value no owner had
/// accepted.
/// </para>
/// <para>
/// Instead the command asks the owner for an explicit target value, and the card
/// afterwards renders whatever the owner published. A failed save simply leaves the
/// previous projection in place, which is the state the database still holds.
/// </para>
/// </remarks>
public partial class PortItemViewModel : ViewModelBase
{
    private readonly Func<PortItemViewModel, bool, Task> _onToggle;
    private readonly Func<PortItemViewModel, bool, Task> _onShowOnMapToggle;
    private readonly Func<PortItemViewModel, Task> _onDelete;
    private readonly Action<PortItemViewModel> _onEdit;
    private readonly ILogger<PortItemViewModel>? _logger;
    private PortConfig _config;
    private PortSessionStatus? _sessionStatus;
    private ModemStatistics? _statistics;

    public Guid Id => _config.Id;

    public string Name => _config.Name;

    public string TypeName => PortTypeDisplayName.ForSettingObject(_config.TypeSettings);

    /// <summary>
    /// What the port is doing right now. It combines the operator's intent with the
    /// runtime session state, so a port that is enabled but still reconnecting reads
    /// as connecting rather than as running.
    /// </summary>
    public string StatusText
    {
        get
        {
            if (!IsEnabled)
            {
                return Localization.Strings.Get("Stopped");
            }

            if (_sessionStatus is not { } status)
            {
                // No session has been reported yet (the coordinator may not have run);
                // the intent is all that is known.
                return Localization.Strings.Get("Running");
            }

            return status.State switch
            {
                PortSessionState.Connected => Localization.Strings.Get("PortStatusConnected"),
                PortSessionState.Connecting => Localization.Strings.Get("PortStatusConnecting"),
                PortSessionState.Degraded => Localization.Strings.Get("PortStatusDegraded"),
                _ when status.NextRetryUtc is not null => Localization.Strings.Format(
                    "PortStatusWaitingToRetry",
                    Math.Max(status.RetryCount, 1)),
                _ => Localization.Strings.Get("PortStatusStarting")
            };
        }
    }

    /// <summary>Consecutive failed connect attempts reported by the session.</summary>
    public int RetryCount => _sessionStatus?.RetryCount ?? 0;

    /// <summary>When the session will next try to connect, if it is waiting.</summary>
    public DateTimeOffset? NextRetryUtc => _sessionStatus?.NextRetryUtc;

    /// <summary>Whether the session reports a live connection.</summary>
    public bool StatusIsConnected => IsEnabled && _sessionStatus?.State == PortSessionState.Connected;

    /// <summary>Whether the session reports a degraded connection.</summary>
    public bool StatusIsDegraded => IsEnabled && _sessionStatus?.State == PortSessionState.Degraded;

    /// <summary>
    /// Whether the port is enabled but neither connected nor degraded, so the card
    /// shows it as working on the connection rather than as healthy.
    /// </summary>
    public bool StatusIsBusy => IsEnabled && !StatusIsConnected && !StatusIsDegraded;

    /// <summary>Whether the operator has switched the port off.</summary>
    public bool StatusIsStopped => !IsEnabled;

    /// <summary>
    /// Last receive and transmit times reported by the session, or
    /// <see langword="null"/> when neither has happened since it started.
    /// </summary>
    public string? ActivityText
    {
        get
        {
            if (_sessionStatus is not { } status)
            {
                return null;
            }

            List<string> parts = [];

            if (FormatActivity(status.LastReceiveUtc) is { } received)
            {
                parts.Add(Localization.Strings.Format("PortLastReceive", received));
            }

            if (FormatActivity(status.LastTransmitUtc) is { } transmitted)
            {
                parts.Add(Localization.Strings.Format("PortLastTransmit", transmitted));
            }

            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    /// <summary>Whether there is any last-receive/transmit activity to show.</summary>
    public bool HasActivity => ActivityText is not null;

    /// <summary>
    /// The session's last error, shown only while the port is meant to be running.
    /// A stopped port reports no error: the operator turned it off on purpose.
    /// </summary>
    public string? ErrorText =>
        IsEnabled && _sessionStatus?.Error is { Length: > 0 } error
            ? Localization.Strings.Format("ErrorPrefix", error)
            : null;

    /// <summary>Whether <see cref="ErrorText"/> has something to show.</summary>
    public bool HasError => ErrorText is not null;

    /// <summary>
    /// Whether the port's modem published receiver statistics. A KISS or APRS-IS port
    /// decodes no audio, so it has none and the card shows no section.
    /// </summary>
    public bool HasStatistics => _statistics is not null;

    /// <summary>Frames the receiver decoded and handed to the packet parser.</summary>
    public string? StatisticsDecodedText => FormatStatistics(
        "PortStatisticsFramesDecoded",
        statistics => statistics.FramesDecoded.ToString(CultureInfo.CurrentCulture));

    /// <summary>
    /// Frames that completed but failed their FCS. A receiver that only hears noise
    /// reports rejections; a receiver that is not running reports nothing at all.
    /// </summary>
    public string? StatisticsRejectedText => FormatStatistics(
        "PortStatisticsFramesRejected",
        statistics => statistics.FramesRejectedByFcs.ToString(CultureInfo.CurrentCulture));

    /// <summary>The measured carrier offset, with whether the receiver is tracking it.</summary>
    public string? StatisticsOffsetText => _statistics is { } statistics
        ? Localization.Strings.Format(
            "PortStatisticsCarrierOffset",
            statistics.EstimatedCarrierOffset.Value.ToString("0.0", CultureInfo.CurrentCulture),
            Localization.Strings.Get(statistics.TuningLocked
                ? "PortStatisticsTuningLocked"
                : "PortStatisticsTuningUnlocked"))
        : null;

    /// <summary>The symbol timing error, in bit periods.</summary>
    public string? StatisticsTimingText => FormatStatistics(
        "PortStatisticsTimingError",
        statistics => statistics.TimingError.ToString("0.00", CultureInfo.CurrentCulture));

    /// <summary>
    /// The slicer's mean symbol confidence, in [0, 1]. A low value is the number that tells an
    /// operator the audio path is too narrow, rather than leaving a failed attempt silent
    /// (ADR-0019, T-058).
    /// </summary>
    public string? StatisticsConfidenceText => FormatStatistics(
        "PortStatisticsSymbolConfidence",
        statistics => statistics.SymbolConfidence.ToString("0.00", CultureInfo.CurrentCulture));

    /// <summary>The sample rate the capture device actually reported.</summary>
    public string? StatisticsRateText => FormatStatistics(
        "PortStatisticsSampleRate",
        statistics => statistics.NegotiatedSampleRate.Value.ToString(CultureInfo.CurrentCulture));

    private string? FormatStatistics(string key, Func<ModemStatistics, string> format) =>
        _statistics is { } statistics ? Localization.Strings.Format(key, format(statistics)) : null;

    private static string? FormatActivity(DateTimeOffset? utc) =>
        utc?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);

    /// <summary>The persisted enablement this card renders.</summary>
    [ObservableProperty]
    public partial bool IsEnabled { get; private set; }

    /// <summary>The persisted map visibility this card renders.</summary>
    [ObservableProperty]
    public partial bool ShowOnMap { get; private set; }

    /// <summary>
    /// Applies the runtime session status for this port and refreshes the rendered
    /// text. Passing <see langword="null"/> means the session has no status yet.
    /// </summary>
    public void ApplySessionStatus(PortSessionStatus? status)
    {
        _sessionStatus = status;
        RaiseStatusProperties();
    }

    /// <summary>
    /// Applies the receiver statistics the port's modem published, or
    /// <see langword="null"/> when it has none to report.
    /// </summary>
    public void ApplyStatistics(ModemStatistics? statistics)
    {
        _statistics = statistics;
        OnPropertyChanged(nameof(HasStatistics));
        OnPropertyChanged(nameof(StatisticsDecodedText));
        OnPropertyChanged(nameof(StatisticsRejectedText));
        OnPropertyChanged(nameof(StatisticsOffsetText));
        OnPropertyChanged(nameof(StatisticsTimingText));
        OnPropertyChanged(nameof(StatisticsConfidenceText));
        OnPropertyChanged(nameof(StatisticsRateText));
    }

    /// <summary>
    /// Applies the persisted configuration this card renders.
    /// </summary>
    /// <remarks>
    /// The owner calls this after a successful save and after every configuration
    /// snapshot, so the card's toggle and map state can only ever show a value an
    /// owner accepted.
    /// </remarks>
    public void ApplyConfiguration(PortConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Id != _config.Id)
        {
            throw new ArgumentException(
                "The configuration belongs to a different port.",
                nameof(config));
        }

        _config = config;

        bool enablementChanged = IsEnabled != config.IsEnabled;
        IsEnabled = config.IsEnabled;
        ShowOnMap = config.ShowOnMap;

        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(TypeName));
        if (enablementChanged)
        {
            RaiseStatusProperties();
        }
    }

    /// <summary>
    /// Refreshes every property the card renders from the session status, so a
    /// single transition updates the text, the indicator, and the details.
    /// </summary>
    private void RaiseStatusProperties()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(RetryCount));
        OnPropertyChanged(nameof(NextRetryUtc));
        OnPropertyChanged(nameof(StatusIsConnected));
        OnPropertyChanged(nameof(StatusIsDegraded));
        OnPropertyChanged(nameof(StatusIsBusy));
        OnPropertyChanged(nameof(StatusIsStopped));
        OnPropertyChanged(nameof(ActivityText));
        OnPropertyChanged(nameof(HasActivity));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
    }

    public PortItemViewModel(
        PortConfig config,
        Func<PortItemViewModel, bool, Task> onToggle,
        Func<PortItemViewModel, bool, Task> onShowOnMapToggle,
        Func<PortItemViewModel, Task> onDelete,
        Action<PortItemViewModel> onEdit,
        ILogger<PortItemViewModel>? logger = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _onToggle = onToggle ?? throw new ArgumentNullException(nameof(onToggle));
        _onShowOnMapToggle = onShowOnMapToggle ?? throw new ArgumentNullException(nameof(onShowOnMapToggle));
        _onDelete = onDelete ?? throw new ArgumentNullException(nameof(onDelete));
        _onEdit = onEdit ?? throw new ArgumentNullException(nameof(onEdit));
        _logger = logger;

        IsEnabled = config.IsEnabled;
        ShowOnMap = config.ShowOnMap;
    }

    /// <summary>
    /// Asks the owner to enable or disable the port. The card only changes once the
    /// owner republishes the configuration, so a rejected change leaves the previous
    /// value visible instead of a value nothing accepted.
    /// </summary>
    [RelayCommand]
    private async Task ToggleEnabledAsync()
    {
        try
        {
            // The callbacks republish the port configuration on the UI thread, and the
            // notification below is read by a bound switch: leaving this thread would
            // raise a property change the control cannot accept.
            await _onToggle(this, !IsEnabled).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            _logger?.LogError(
                exception,
                "Enabling port {PortName} ({PortId}) failed.",
                Name,
                Id);
        }

        // The switch is a one-way projection of the persisted value. Re-raising the
        // value after the owner ran is what returns the control to the accepted
        // state: on success it is already there, on failure the toggle springs back
        // instead of showing a change nothing saved.
        OnPropertyChanged(nameof(IsEnabled));
    }

    /// <summary>
    /// Asks the owner to show or hide the port on the map.
    /// </summary>
    [RelayCommand]
    private async Task ToggleShowOnMapAsync()
    {
        try
        {
            await _onShowOnMapToggle(this, !ShowOnMap).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            _logger?.LogError(
                exception,
                "Changing the map visibility of port {PortName} ({PortId}) failed.",
                Name,
                Id);
        }

        OnPropertyChanged(nameof(ShowOnMap));
    }

    [RelayCommand]
    private void Edit() => _onEdit(this);

    [RelayCommand]
    private async Task DeleteAsync() => await _onDelete(this).ConfigureAwait(true);

    /// <summary>
    /// The configuration this card represents, including the values the operator
    /// confirmed. Used by the editor as its starting snapshot.
    /// </summary>
    public PortConfig BuildConfig() =>
        // Return a copy: the item's config is a snapshot of service state and
        // must not be mutated as a side effect of opening the edit form.
        _config.Clone();
}
