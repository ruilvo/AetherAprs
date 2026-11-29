// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Data.Entities;
using AetherAprs.Factories.ViewModels;
using AetherAprs.Localization;
using AetherAprs.Models.Aprs;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Packets;
using AetherAprs.Services.UI;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

namespace AetherAprs.ViewModels.Pages;

/// <summary>
/// ViewModel for the Packets page showing the most recent packet per callsign,
/// object, and item. Supports instant client-side search and lazy-load pagination.
/// </summary>
public partial class PacketsViewModel : ViewModelBase, IDisposable, IPageLoadable
{
    private const int PageSize = 50;

    /// <summary>
    /// How long a burst of stored packets is collected before the list is reloaded.
    /// </summary>
    private const int ReloadDebounceMilliseconds = 500;

    private readonly IPacketQueryService _packetQueryService;
    private readonly IPacketStorageService _packetStorageService;
    private readonly INavigationService _navigationService;
    private readonly IPacketDetailsViewModelFactory _packetDetailsFactory;
    private readonly IObjectDetailsViewModelFactory _objectDetailsFactory;
    private readonly IConfigurationService _configurationService;
    private readonly IPacketViewFilterService _filterService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly ILogger<PacketsViewModel> _logger;
    private readonly ObjectsViewModel _objectsViewModel;
    private readonly SearchViewModel _searchViewModel;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly List<PacketSummary> _allSummaries = [];
    private readonly List<PacketSummary> _filteredSummaries = [];
    private bool _disposed;
    private int _debounceScheduled;
    private int _visibleCount;

    [ObservableProperty]
    public partial string Title { get; set; } = Strings.Get("Packets");

    /// <summary>
    /// Gets or sets the current search query text.
    /// When set, triggers client-side filtering of already-loaded packets.
    /// </summary>
    public string SearchQuery
    {
        get;
        set
        {
            if (field != value)
            {
                field = value ?? string.Empty;
                OnPropertyChanged(nameof(SearchQuery));
                ApplyFilterAndReset();
            }
        }
    } = string.Empty;

    [ObservableProperty]
    public partial ObservableCollection<PacketSummary> Packets { get; set; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool HasAnyPackets { get; set; }

    /// <summary>
    /// True when packets exist in the database but none match the current search
    /// query (drives the "no packets found" empty state).
    /// </summary>
    [ObservableProperty]
    public partial bool HasNoVisiblePackets { get; set; }

    [ObservableProperty]
    public partial bool HasMore { get; set; }


    public PacketsViewModel(
        IPacketQueryService packetQueryService,
        IPacketStorageService packetStorageService,
        INavigationService navigationService,
        IPacketDetailsViewModelFactory packetDetailsFactory,
        IObjectDetailsViewModelFactory objectDetailsFactory,
        IConfigurationService configurationService,
        IPacketViewFilterService filterService,
        IUiDispatcher uiDispatcher,
        ILogger<PacketsViewModel> logger,
        ObjectsViewModel objectsViewModel,
        SearchViewModel searchViewModel)
    {
        _packetQueryService = packetQueryService;
        _packetStorageService = packetStorageService;
        _navigationService = navigationService;
        _packetDetailsFactory = packetDetailsFactory;
        _objectDetailsFactory = objectDetailsFactory;
        _configurationService = configurationService;
        _filterService = filterService;
        _uiDispatcher = uiDispatcher;
        _logger = logger;
        _objectsViewModel = objectsViewModel;
        _searchViewModel = searchViewModel;

        // Subscribe to filter changes (from filter service) and packet storage events
        _filterService.FiltersChanged += OnFiltersChanged;
        _packetStorageService.PacketStored += OnPacketStored;
    }

    /// <summary>
    /// Reloads the list. The shell calls this whenever the page becomes current.
    /// </summary>
    public Task LoadAsync(CancellationToken cancellationToken = default) => ReloadAsync();

    private void OnFiltersChanged(object? sender, EventArgs e) => _uiDispatcher.Post(RequestReload);

    private void OnPacketStored(object? sender, EventArgs e) => ScheduleDebouncedReload();

    private void RequestReload() => _ = ReloadAsync();

    /// <summary>
    /// Reloads the list behind a gate, so a reload requested while one is running
    /// queues behind it instead of interleaving with it and letting the older read
    /// win the collection.
    /// </summary>
    private async Task ReloadAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _reloadGate.WaitAsync(_lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            await LoadPacketsAsync().ConfigureAwait(true);
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    private void ScheduleDebouncedReload()
    {
        // A burst of stored packets must produce one reload, not one per packet, and
        // this arrives on the ingest thread, so the flag is exchanged rather than read.
        if (Interlocked.Exchange(ref _debounceScheduled, 1) == 1)
        {
            return;
        }

        _ = DebouncedReloadAsync();
    }

    private async Task DebouncedReloadAsync()
    {
        try
        {
            await Task.Delay(ReloadDebounceMilliseconds, _lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Volatile.Write(ref _debounceScheduled, 0);
        _uiDispatcher.Post(RequestReload);
    }

    private async Task LoadPacketsAsync()
    {
        try
        {
            IsLoading = true;

            // Get the time cutoff from the shared filter service
            // (respects LoadHistoryOnStartup, time range, and session start)
            DateTimeOffset? cutoffTime = _filterService.GetCutoffTime();

            // Load most recent station packets, objects, and items. Object/item
            // reports are excluded from the per-callsign list (they belong to the
            // named report, not the reporting station) and loaded separately so they
            // appear under their own name. The display range is part of each query,
            // so a "last month" selection is not silently reduced to the newest
            // report per station.
            IEnumerable<PacketRecord> stationPackets = (await _packetQueryService.GetMostRecentPacketsAsync(cutoffTime: cutoffTime).ConfigureAwait(false))
                .Values
                .Where(r => r.Object == null && r.Item == null);
            IReadOnlyList<PacketRecord> objectPackets = await _packetQueryService.GetMostRecentObjectsAsync(cutoffTime: cutoffTime).ConfigureAwait(false);
            IReadOnlyList<PacketRecord> itemPackets = await _packetQueryService.GetMostRecentItemsAsync(cutoffTime: cutoffTime).ConfigureAwait(false);

            List<PacketRecord> all = [.. stationPackets];
            all.AddRange(objectPackets);
            all.AddRange(itemPackets);

            // Sort by most recent first
            List<PacketRecord> packets = [.. all.OrderByDescending(r => r.Id)];

            _logger.LogInformation("Loaded {Count} packets from database with time filter", packets.Count);

            // Build the list of summaries
            _allSummaries.Clear();
            foreach (PacketRecord record in packets)
            {
                _allSummaries.Add(CreateSummary(record));
            }

            // Re-apply the current search filter and reset pagination.
            ApplyFilterAndReset();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load packets from database");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private static PacketSummary CreateSummary(PacketRecord record)
    {
        bool isObject = record.Object != null || record.Item != null;
        string source = isObject
            ? (record.Object?.Name ?? record.Item?.Name ?? string.Empty)
            : AprsSsidExtensions.FormatCallsign(record.SourceBase, record.SourceSsid);

        return new PacketSummary
        {
            Source = source,
            PacketType = record.PacketType,
            // Convert UTC timestamp to local time for display
            ReceivedAt = new DateTimeOffset(record.Timestamp, TimeSpan.Zero).ToLocalTime(),
            Preview = GetPacketPreview(record),
            IsObject = isObject
        };
    }

    private static string GetPacketPreview(PacketRecord record)
    {
        if (record.Position != null)
        {
            return Strings.Format("PreviewLatLon",
                record.Position.Location.Latitude.ToString("F4", CultureInfo.InvariantCulture),
                record.Position.Location.Longitude.ToString("F4", CultureInfo.InvariantCulture));
        }

        if (record.Object != null)
        {
            return string.IsNullOrEmpty(record.Object.Comment)
                ? Strings.Format("PreviewLatLon",
                    record.Object.Location.Latitude.ToString("F4", CultureInfo.InvariantCulture),
                    record.Object.Location.Longitude.ToString("F4", CultureInfo.InvariantCulture))
                : record.Object.Comment;
        }

        if (record.Item != null)
        {
            return string.IsNullOrEmpty(record.Item.Comment)
                ? Strings.Format("PreviewLatLon",
                    record.Item.Location.Latitude.ToString("F4", CultureInfo.InvariantCulture),
                    record.Item.Location.Longitude.ToString("F4", CultureInfo.InvariantCulture))
                : record.Item.Comment;
        }

        if (record.Message != null)
        {
            string addressee = AprsSsidExtensions.FormatCallsign(record.Message.AddresseeBase, record.Message.AddresseeSsid);
            return Strings.Format("PreviewMessageTo", addressee, record.Message.Text);
        }

        if (record.Status != null)
        {
            return record.Status.Text;
        }

        if (record.Weather?.Temperature != null)
        {
            return Strings.Format("PreviewTemperature",
                record.Weather.Temperature.Value.ToString("F1", CultureInfo.InvariantCulture));
        }

        return record.RawInfo != null && record.RawInfo.Length > 40 ? record.RawInfo[..40] + "..." : record.RawInfo ?? "";
    }

    /// <summary>
    /// Recomputes the filtered list from the current search query and resets the
    /// pagination to the first page.
    /// </summary>
    private void ApplyFilterAndReset()
    {
        RebuildFiltered();
        _visibleCount = Math.Min(PageSize, _filteredSummaries.Count);
        HasAnyPackets = _allSummaries.Count > 0;
        HasNoVisiblePackets = _allSummaries.Count > 0 && _filteredSummaries.Count == 0;
        HasMore = _visibleCount < _filteredSummaries.Count;

        Packets.Clear();
        for (int index = 0; index < _visibleCount; index++)
        {
            Packets.Add(_filteredSummaries[index]);
        }
    }

    private void RebuildFiltered()
    {
        string query = SearchQuery?.Trim() ?? string.Empty;
        _filteredSummaries.Clear();

        if (query.Length == 0)
        {
            _filteredSummaries.AddRange(_allSummaries);
            return;
        }

        foreach (PacketSummary summary in _allSummaries)
        {
            if (MatchesSearch(summary, query))
            {
                _filteredSummaries.Add(summary);
            }
        }
    }

    private static bool MatchesSearch(PacketSummary summary, string query) => (summary.Source?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || (summary.Preview?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>
    /// Appends the next page of summaries to the visible collection. Invoked by the
    /// page when the scroll position reaches the bottom.
    /// </summary>
    [RelayCommand]
    private void LoadMore()
    {
        if (!HasMore)
        {
            return;
        }

        int next = Math.Min(_visibleCount + PageSize, _filteredSummaries.Count);
        for (int index = _visibleCount; index < next; index++)
        {
            Packets.Add(_filteredSummaries[index]);
        }

        _visibleCount = next;
        HasMore = _visibleCount < _filteredSummaries.Count;
    }

    [RelayCommand]
    private void OpenPacketDetails(PacketSummary? summary)
    {
        if (summary is null)
        {
            return;
        }

        // Objects and items open the object details page; stations open packet
        // details. Both are keyed by the summary's Source (object name or callsign).
        if (summary.IsObject)
        {
            ObjectDetailsViewModel objectVm = _objectDetailsFactory.Create(summary.Source);
            _navigationService.NavigateTo(objectVm);
            return;
        }

        PacketDetailsViewModel vm = _packetDetailsFactory.Create(summary.Source);
        _navigationService.NavigateTo(vm);
    }

    [RelayCommand]
    private void OpenObjects() => _navigationService.NavigateTo(_objectsViewModel);

    [RelayCommand]
    private void OpenSearch() => _navigationService.NavigateTo(_searchViewModel);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _filterService.FiltersChanged -= OnFiltersChanged;
        _packetStorageService.PacketStored -= OnPacketStored;
        _lifetime.Cancel();

        // The gate is only ever awaited, so it owns nothing to release; disposing it
        // while a reload unwinds would fault that reload instead.
        _lifetime.Dispose();
    }
}

/// <summary>
/// Summary of a packet for display in the list.
/// </summary>
public partial class PacketSummary : ObservableObject
{
    [ObservableProperty]
    public partial string Source { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PacketType { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DateTimeOffset ReceivedAt { get; set; }

    [ObservableProperty]
    public partial string Preview { get; set; } = string.Empty;

    /// <summary>
    /// True when this summary represents an object/item report (keyed by its name)
    /// rather than a station (keyed by its callsign).
    /// </summary>
    [ObservableProperty]
    public partial bool IsObject { get; set; }
}
