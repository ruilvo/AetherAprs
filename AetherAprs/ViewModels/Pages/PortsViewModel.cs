// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Factories.ViewModels;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Ports;
using AetherAprs.Services.UI;
using AetherAprs.ViewModels.Components;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

namespace AetherAprs.ViewModels.Pages;

public partial class PortsViewModel : ViewModelBase, IDisposable, IPageLoadable
{
    private readonly IPortService _portService;
    private readonly IConfigurationService _configurationService;
    private readonly INavigationService _navigationService;
    private readonly IConfirmationDialogService _confirmationDialogService;
    private readonly ITransientFeedbackService? _transientFeedbackService;
    private readonly IUiDispatcher? _uiDispatcher;
    private readonly ISessionStatusSource? _sessionStatusSource;
    private readonly IRuntimePortTelemetry? _portTelemetry;
    private readonly ILogger<PortsViewModel> _logger;
    private readonly ILoggerFactory _loggerFactory;

    [ObservableProperty]
    public partial string Title { get; set; } = Localization.Strings.Get("Ports");

    public ObservableCollection<PortItemViewModel> PortItems { get; } = [];
    public bool HasPorts => PortItems.Count > 0;

    public PortsViewModel(
        IPortService portService,
        IConfigurationService configurationService,
        INavigationService navigationService,
        IConfirmationDialogService confirmationDialogService,
        ILogger<PortsViewModel> logger,
        ILoggerFactory loggerFactory,
        ITransientFeedbackService? transientFeedbackService = null,
        IUiDispatcher? uiDispatcher = null,
        ISessionStatusSource? sessionStatusSource = null,
        IRuntimePortTelemetry? portTelemetry = null)
    {
        _portService = portService;
        _configurationService = configurationService;
        _navigationService = navigationService;
        _confirmationDialogService = confirmationDialogService;
        _transientFeedbackService = transientFeedbackService;
        _uiDispatcher = uiDispatcher;
        _sessionStatusSource = sessionStatusSource;
        _portTelemetry = portTelemetry;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _portService.PortsChanged += OnPortsChanged;

        if (_sessionStatusSource is not null)
        {
            _sessionStatusSource.StateChanged += OnSessionStateChanged;
        }

        LoadPorts();
    }

    /// <summary>
    /// Reconciles the list with the owner's snapshot when the page becomes current, so
    /// a session status that changed while the page was hidden is shown immediately.
    /// </summary>
    public Task LoadAsync(CancellationToken cancellationToken = default)
    {
        LoadPorts();
        return Task.CompletedTask;
    }

    private void LoadPorts()
    {
        // The list is reconciled, not rebuilt: a rebuild would replace every card and
        // drop the runtime session status the operator is reading, so the page would
        // flash "starting" every time any port was saved.
        List<Guid> removed = [];
        foreach (PortItemViewModel item in PortItems)
        {
            if (_portService.Ports.All(port => port.Id != item.Id))
            {
                removed.Add(item.Id);
            }
        }

        foreach (Guid id in removed)
        {
            for (int index = PortItems.Count - 1; index >= 0; index--)
            {
                if (PortItems[index].Id == id)
                {
                    PortItems.RemoveAt(index);
                }
            }
        }

        foreach (PortConfig port in _portService.Ports)
        {
            PortItemViewModel? item = null;
            foreach (PortItemViewModel candidate in PortItems)
            {
                if (candidate.Id == port.Id)
                {
                    item = candidate;
                    break;
                }
            }

            if (item is null)
            {
                item = new PortItemViewModel(
                    port,
                    OnTogglePortAsync,
                    OnToggleShowOnMapAsync,
                    OnDeletePortAsync,
                    OnEditPort,
                    _loggerFactory.CreateLogger<PortItemViewModel>());
                PortItems.Add(item);
                item.ApplySessionStatus(FindSessionStatus(port.Id));
                item.ApplyStatistics(_portTelemetry?.GetStatistics(port.Id));
                continue;
            }

            // An existing card re-projects the owner's snapshot: this is how a toggle
            // that the service accepted, and a toggle it rejected, both end at the
            // value the database actually holds.
            item.ApplyConfiguration(port);
            item.ApplySessionStatus(FindSessionStatus(port.Id));
            item.ApplyStatistics(_portTelemetry?.GetStatistics(port.Id));
        }

        OnPropertyChanged(nameof(HasPorts));
    }

    private PortSessionStatus? FindSessionStatus(Guid portId)
    {
        if (_sessionStatusSource is null)
        {
            return null;
        }

        foreach (PortSessionStatus status in _sessionStatusSource.Ports)
        {
            if (status.PortId == portId)
            {
                return status;
            }
        }

        return null;
    }

    private void OnSessionStateChanged(object? sender, SessionStateChangedEventArgs args)
    {
        if (_uiDispatcher is null)
        {
            ApplySessionStatuses(args.Snapshot.Ports);
        }
        else
        {
            _uiDispatcher.Post(() => ApplySessionStatuses(args.Snapshot.Ports));
        }
    }

    private void ApplySessionStatuses(IReadOnlyList<PortSessionStatus> statuses)
    {
        foreach (PortItemViewModel item in PortItems)
        {
            PortSessionStatus? status = null;
            foreach (PortSessionStatus candidate in statuses)
            {
                if (candidate.PortId == item.Id)
                {
                    status = candidate;
                    break;
                }
            }

            item.ApplySessionStatus(status);

            // Receiver counters change with every decoded frame and a received packet
            // already moves the session status, so the card re-reads the snapshot the
            // modem owns whenever the status settles.
            item.ApplyStatistics(_portTelemetry?.GetStatistics(item.Id));
        }
    }

    private void OnPortsChanged(object? sender, EventArgs e)
    {
        if (_uiDispatcher is null)
        {
            LoadPorts();
        }
        else
        {
            _uiDispatcher.Post(LoadPorts);
        }
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _portService.PortsChanged -= OnPortsChanged;

        if (_sessionStatusSource is not null)
        {
            _sessionStatusSource.StateChanged -= OnSessionStateChanged;
        }
    }

    private async Task OnTogglePortAsync(PortItemViewModel item, bool enable)
    {
        _logger.LogInformation(
            "Set port {PortName} ({PortId}) enabled={Enable}",
            item.Name,
            item.Id,
            enable);
        await _portService.SetPortEnabledAsync(item.Id, enable).ConfigureAwait(true);
        _transientFeedbackService?.Show(Localization.Strings.Format(
            enable ? "PortStartedFeedback" : "PortStoppedFeedback", item.Name));
    }

    private async Task OnToggleShowOnMapAsync(PortItemViewModel item, bool showOnMap)
    {
        _logger.LogInformation(
            "Set port {PortName} ({PortId}) showOnMap={ShowOnMap}",
            item.Name,
            item.Id,
            showOnMap);
        await _portService.SetPortShowOnMapAsync(item.Id, showOnMap).ConfigureAwait(true);
    }

    private async Task OnDeletePortAsync(PortItemViewModel item)
    {
        bool confirmed = await _confirmationDialogService.ShowConfirmationAsync(
            Localization.Strings.Get("DeletePort"),
            Localization.Strings.Format("DeletePortConfirmation", item.Name)).ConfigureAwait(true);

        if (!confirmed)
        {
            return;
        }

        _logger.LogInformation("Remove port {PortName} ({PortId})", item.Name, item.Id);
        await _portService.RemovePortAsync(item.Id).ConfigureAwait(true);
    }

    public void OnEditPort(PortItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _logger.LogInformation("Edit port {PortName} ({PortId})", item.Name, item.Id);
        PortConfig config = item.BuildConfig();
        _navigationService.NavigateTo<AddEditPortViewModel>(vm => vm.Initialize(
            _configurationService.Current.Aprs.Callsign,
            GetNextPortNumber(),
            config));
    }

    [RelayCommand]
    public void AddPort()
    {
        _logger.LogInformation("Add port requested");
        _navigationService.NavigateTo<AddEditPortViewModel>(vm => vm.Initialize(
            _configurationService.Current.Aprs.Callsign,
            GetNextPortNumber()));
    }

    public int GetNextPortNumber()
    {
        // Default names embed the number, and that number must stay unique across
        // port types: counting APRS-IS ports alone reused a KISS number when two
        // KISS ports existed and ignored the numbers a deleted port had already
        // used.
        int highest = 0;
        foreach (PortConfig port in _portService.Ports)
        {
            int number = DefaultNameNumber(port);
            if (number > highest)
            {
                highest = number;
            }
        }

        // A custom name carries no number, so the configured port count is the
        // best lower bound the editor can offer.
        return (highest == 0 ? _portService.Ports.Count : highest) + 1;
    }

    private static int DefaultNameNumber(PortConfig port)
    {
        if (port.TypeSettings is not { } settings)
        {
            return 0;
        }

        string template = PortTypeDisplayName.DefaultNameTemplate(settings.Type);

        // Formatting with an empty argument yields the localized prefix
        // ("APRS-IS Port ", "KISS Port ") that the editor prepends to a number.
        string prefix = Localization.Strings.Format(template, string.Empty);
        return port.Name.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(port.Name.AsSpan(prefix.Length), out int number)
                ? number
                : 0;
    }
}
