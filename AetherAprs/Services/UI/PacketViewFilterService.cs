// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

using AetherAprs.Configuration;
using AetherAprs.Configuration.Settings;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Ports;

namespace AetherAprs.Services.UI;

/// <summary>
/// Shared service that manages packet filtering state for both the packets list
/// and map display. Ensures consistent filtering logic across all views.
/// </summary>
public interface IPacketViewFilterService
{
    /// <summary>
    /// Event raised when filters change (time range, port visibility, settings).
    /// Consumers should rebuild their filtered views when this event fires.
    /// </summary>
    event EventHandler? FiltersChanged;

    /// <summary>
    /// Gets or sets the text the operator typed to narrow the packet list and the
    /// map. An empty text keeps every station and object.
    /// </summary>
    /// <remarks>
    /// The text is one piece of state for both views: what is typed on the packets
    /// page also narrows the map, so the two never show different sets of stations.
    /// </remarks>
    string FilterText { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a filter searches every stored packet
    /// instead of only the packets inside the display time range.
    /// </summary>
    /// <remarks>
    /// This only widens a search: with no filter text the display range still applies,
    /// because showing all history unfiltered is a different question from finding
    /// something in it.
    /// </remarks>
    bool SearchAllHistory { get; set; }

    /// <summary>
    /// Calculates the cutoff time for packet display based on current settings.
    /// Returns null if all packets should be shown (no time filtering).
    /// Respects LoadHistoryOnStartup setting - if false, uses session start time as floor.
    /// Returns null as well while a non-empty filter searches all history, so the
    /// store answers the search instead of the display range.
    /// </summary>
    DateTimeOffset? GetCutoffTime();

    /// <summary>
    /// Gets the set of port IDs that should be visible on the map based on
    /// current port configuration.
    /// </summary>
    HashSet<Guid> GetVisiblePortIds();
}

/// <summary>
/// Implementation of shared packet filtering logic.
/// </summary>
public sealed class PacketViewFilterService : IPacketViewFilterService, IDisposable
{
    private readonly IConfigurationService _configurationService;
    private readonly IPortService _portService;
    private readonly TimeProvider _timeProvider;
    private readonly DateTimeOffset _sessionStartedUtc;
    private bool _disposed;

    // Read by the map rebuild loop and written by the packets page, so both fields
    // are volatile: a rebuild that starts while the operator is typing must see the
    // text that was already committed, never a torn or reordered read.
    private volatile string _filterText = string.Empty;
    private volatile bool _searchAllHistory;

    public event EventHandler? FiltersChanged;

    public string FilterText
    {
        get => _filterText;
        set
        {
            // Kept exactly as typed: trimming here would fight the text box binding,
            // which writes back what it is given and would never let a space be typed.
            string text = value ?? string.Empty;
            if (!string.Equals(_filterText, text, StringComparison.Ordinal))
            {
                _filterText = text;
                RaiseFiltersChanged();
            }
        }
    }

    public bool SearchAllHistory
    {
        get => _searchAllHistory;
        set
        {
            if (_searchAllHistory != value)
            {
                _searchAllHistory = value;
                RaiseFiltersChanged();
            }
        }
    }

    public PacketViewFilterService(
        IConfigurationService configurationService,
        IPortService portService,
        TimeProvider timeProvider)
    {
        _configurationService = configurationService ?? throw new ArgumentNullException(nameof(configurationService));
        _portService = portService ?? throw new ArgumentNullException(nameof(portService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        // The floor that "do not load history" imposes is the instant this process
        // started showing packets, so it is taken from the clock the filters use.
        _sessionStartedUtc = _timeProvider.GetUtcNow();

        // Subscribe to settings and port changes that affect filtering
        _configurationService.SettingsChanged += OnSettingsChanged;
        _portService.PortsChanged += OnPortsChanged;
    }

    public DateTimeOffset? GetCutoffTime()
    {
        // A search that reaches past the display range asks the store instead of the
        // window: the whole point of the toggle is finding something the range hides.
        if (_searchAllHistory && !string.IsNullOrWhiteSpace(_filterText))
        {
            return null;
        }

        AprsSettings aprs = _configurationService.Current.Aprs;
        DateTimeOffset? cutoffTime = CalculateCutoffTime(aprs.DisplayTimeRange, aprs.CustomDisplayTimeRangeHours);

        // If LoadHistoryOnStartup is false, use session start time as floor
        // This ensures fresh start when the setting is disabled
        if (!aprs.LoadHistoryOnStartup)
        {
            if (!cutoffTime.HasValue || _sessionStartedUtc > cutoffTime.Value)
            {
                cutoffTime = _sessionStartedUtc;
            }
        }

        return cutoffTime;
    }

    public HashSet<Guid> GetVisiblePortIds() => [.. _portService.Ports
            .Where(p => p.ShowOnMap)
            .Select(p => p.Id)];

    private void OnPortsChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            RaiseFiltersChanged();
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            RaiseFiltersChanged();
        }
    }

    private void RaiseFiltersChanged() => FiltersChanged?.Invoke(this, EventArgs.Empty);

    private DateTimeOffset? CalculateCutoffTime(PacketDisplayTimeRange timeRange, int customHours)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();

        return timeRange switch
        {
            PacketDisplayTimeRange.All => null,
            PacketDisplayTimeRange.LastHour => now.AddHours(-1),
            PacketDisplayTimeRange.LastDay => now.AddDays(-1),
            PacketDisplayTimeRange.LastWeek => now.AddDays(-7),
            PacketDisplayTimeRange.LastMonth => now.AddDays(-30),
            PacketDisplayTimeRange.Custom => now.AddHours(-customHours),
            _ => now.AddHours(-24)
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _configurationService.SettingsChanged -= OnSettingsChanged;
        _portService.PortsChanged -= OnPortsChanged;
    }
}
