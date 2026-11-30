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
/// object, and item. Supports a shared station/object filter (which also narrows
/// the map) and lazy-load pagination.
/// </summary>
public partial class PacketsViewModel : ViewModelBase, IDisposable, IPageLoadable
{
    private const int PageSize = 50;

    /// <summary>
    /// How long a burst of stored packets is collected before the list is reloaded.
    /// </summary>
    private const int ReloadDebounceMilliseconds = 500;

    /// <summary>
    /// How long the operator is given to keep typing before a filter change is turned
    /// into a query, so a search term costs one read instead of one per keystroke.
    /// </summary>
    private const int FilterDebounceMilliseconds = 350;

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
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly List<PacketSummary> _loadedSummaries = [];
    private bool _disposed;
    private int _debounceScheduled;
    private int _visibleCount;

    [ObservableProperty]
    public partial string Title { get; set; } = Strings.Get("Packets");

    /// <summary>
    /// Gets or sets the filter text. It is shared with the map through
    /// <see cref="IPacketViewFilterService"/>, so the page and the map always narrow
    /// to the same stations and objects.
    /// </summary>
    public string SearchQuery
    {
        get => _filterService.FilterText;
        set
        {
            if (!string.Equals(_filterService.FilterText, value ?? string.Empty, StringComparison.Ordinal))
            {
                _filterService.FilterText = value ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the filter reaches past the display
    /// time range into everything stored.
    /// </summary>
    public bool SearchAllHistory
    {
        get => _filterService.SearchAllHistory;
        set
        {
            if (_filterService.SearchAllHistory != value)
            {
                _filterService.SearchAllHistory = value;
                OnPropertyChanged();
            }
        }
    }

    [ObservableProperty]
    public partial ObservableCollection<PacketSummary> Packets { get; set; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool HasAnyPackets { get; set; }

    /// <summary>
    /// True when the current filter matches nothing, so the page can say "no packets
    /// found" instead of "no packets received yet".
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
        ObjectsViewModel objectsViewModel)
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

        // Subscribe to filter changes (from filter service) and packet storage events
        _filterService.FiltersChanged += OnFiltersChanged;
        _packetStorageService.PacketStored += OnPacketStored;
    }

    /// <summary>
    /// Reloads the list. The shell calls this whenever the page becomes current.
    /// </summary>
    public Task LoadAsync(CancellationToken cancellationToken = default) => ReloadAsync();

    /// <summary>
    /// A filter change is debounced rather than applied immediately: it is raised per
    /// keystroke, and the text it carries is read when the reload finally runs, so a
    /// superseded keystroke never costs a read of its own.
    /// </summary>
    private void OnFiltersChanged(object? sender, EventArgs e) => ScheduleReload(FilterDebounceMilliseconds);

    private void OnPacketStored(object? sender, EventArgs e) => ScheduleReload(ReloadDebounceMilliseconds);

    /// <summary>
    /// Gets the reload requested by the latest filter or storage change. Tests await
    /// it instead of sleeping through the debounce, which is what keeps the ordering
    /// cases deterministic.
    /// </summary>
    internal Task? PendingReload { get; private set; }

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

    private void ScheduleReload(int delayMilliseconds)
    {
        // A burst of stored packets must produce one reload, not one per packet, and
        // this arrives on the ingest thread, so the flag is exchanged rather than read.
        if (Interlocked.Exchange(ref _debounceScheduled, 1) == 1)
        {
            return;
        }

        PendingReload = DebouncedReloadAsync(delayMilliseconds);
    }

    private async Task DebouncedReloadAsync(int delayMilliseconds)
    {
        try
        {
            await Task.Delay(delayMilliseconds, _lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Volatile.Write(ref _debounceScheduled, 0);

        // The reload writes the bound collections, so it runs on the UI thread. The
        // debounce task completes when that reload does, which is what lets a test
        // await one pending reload instead of sleeping through the delay.
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _uiDispatcher.Post(() => _ = RunReloadAndSignalAsync(completion));
        await completion.Task.ConfigureAwait(false);
    }

    private async Task RunReloadAndSignalAsync(TaskCompletionSource completion)
    {
        try
        {
            await ReloadAsync().ConfigureAwait(true);
            completion.TrySetResult();
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }

    private async Task LoadPacketsAsync()
    {
        try
        {
            IsLoading = true;

            // The cutoff comes from the shared filter service: it carries the display
            // range and LoadHistoryOnStartup, and it yields no cutoff at all while a
            // filter searches all history, so the toggle widens what is read instead
            // of hiding rows after the fact.
            DateTimeOffset? cutoffTime = _filterService.GetCutoffTime();
            string filterText = _filterService.FilterText;
            string? stationFilter = filterText.Length > 0 ? filterText : null;

            // Load most recent station packets, objects, and items. Object/item
            // reports are excluded from the per-callsign list (they belong to the
            // named report, not the reporting station) and loaded separately so they
            // appear under their own name. The display range and the filter are part
            // of each query, so what is read is what is shown.
            IEnumerable<PacketRecord> stationPackets = (await _packetQueryService
                    .GetMostRecentPacketsAsync(cutoffTime: cutoffTime, filterText: stationFilter)
                    .ConfigureAwait(false))
                .Values
                .Where(r => r.Object == null && r.Item == null);
            IReadOnlyList<PacketRecord> objectPackets = await _packetQueryService
                .GetMostRecentObjectsAsync(cutoffTime: cutoffTime, filterText: stationFilter)
                .ConfigureAwait(false);
            IReadOnlyList<PacketRecord> itemPackets = await _packetQueryService
                .GetMostRecentItemsAsync(cutoffTime: cutoffTime, filterText: stationFilter)
                .ConfigureAwait(false);

            List<PacketRecord> all = [.. stationPackets];
            all.AddRange(objectPackets);
            all.AddRange(itemPackets);

            // Sort by most recent first
            List<PacketRecord> packets = [.. all.OrderByDescending(r => r.Id)];

            _logger.LogInformation(
                "Loaded {Count} packets from database within the display range and filter",
                packets.Count);

            _loadedSummaries.Clear();
            foreach (PacketRecord record in packets)
            {
                _loadedSummaries.Add(CreateSummary(record));
            }

            ResetPaging();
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
            : record.Source.Text;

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
    /// Publishes the first page of the rows the store returned and resets pagination.
    /// </summary>
    private void ResetPaging()
    {
        _visibleCount = Math.Min(PageSize, _loadedSummaries.Count);
        HasAnyPackets = _loadedSummaries.Count > 0;
        HasNoVisiblePackets = _loadedSummaries.Count == 0 && !string.IsNullOrWhiteSpace(_filterService.FilterText);
        HasMore = _visibleCount < _loadedSummaries.Count;

        Packets.Clear();
        for (int index = 0; index < _visibleCount; index++)
        {
            Packets.Add(_loadedSummaries[index]);
        }
    }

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

        int next = Math.Min(_visibleCount + PageSize, _loadedSummaries.Count);
        for (int index = _visibleCount; index < next; index++)
        {
            Packets.Add(_loadedSummaries[index]);
        }

        _visibleCount = next;
        HasMore = _visibleCount < _loadedSummaries.Count;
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
