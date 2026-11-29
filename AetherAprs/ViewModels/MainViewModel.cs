// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading.Tasks;

using AetherAprs.Services.UI;
using AetherAprs.ViewModels.Pages;

using Avalonia.Controls;

using CommunityToolkit.Mvvm.ComponentModel;

using Microsoft.Extensions.Logging;

namespace AetherAprs.ViewModels;

/// <summary>
/// The application shell: owns the tab selection, the overlay page and the moment a
/// page is asked to load.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    private readonly INavigationService _navigationService;
    private readonly IKeyboardInsetsService _keyboardInsetsService;
    private readonly ILogger<MainViewModel> _logger;
    private ViewModelBase? _previousOverlay;

    [ObservableProperty]
    public partial int SelectedTabIndex { get; set; }

    [ObservableProperty]
    public partial ViewModelBase? OverlayViewModel { get; set; }

    public bool IsOverlayVisible => OverlayViewModel != null;

    public HomeViewModel HomeViewModel { get; }
    public MessagesViewModel MessagesViewModel { get; }
    public PacketsViewModel PacketsViewModel { get; }
    public PortsViewModel PortsViewModel { get; }
    public SettingsViewModel SettingsViewModel { get; }

    public MainViewModel(
        INavigationService navService,
        IKeyboardInsetsService keyboardInsetsService,
        ILogger<MainViewModel> logger,
        HomeViewModel homeViewModel,
        MessagesViewModel messagesViewModel,
        PacketsViewModel packetsViewModel,
        PortsViewModel portsViewModel,
        SettingsViewModel settingsViewModel)
    {
        _navigationService = navService;
        _keyboardInsetsService = keyboardInsetsService;
        _logger = logger;
        HomeViewModel = homeViewModel;
        MessagesViewModel = messagesViewModel;
        PacketsViewModel = packetsViewModel;
        PortsViewModel = portsViewModel;
        SettingsViewModel = settingsViewModel;

        _navigationService.CurrentViewModelChanged += OnCurrentViewModelChanged;
        _navigationService.NavigateTo<HomeViewModel>();
    }

    /// <summary>
    /// Wires the keyboard insets service to the window's TopLevel. Called by
    /// MainView once its TopLevel is available; avoids service-locator use in the view.
    /// </summary>
    public void InitializeKeyboardInsets(TopLevel topLevel) => _keyboardInsetsService.Initialize(topLevel);

    /// <summary>
    /// Records a failure the shell's view could not handle itself, so an optional
    /// platform step that fails is still visible in the log.
    /// </summary>
    /// <param name="operation">What the view was doing.</param>
    /// <param name="exception">The failure.</param>
    public void ReportFailure(string operation, Exception exception) =>
        _logger.LogError(exception, "Failed to {Operation}", operation);

    partial void OnOverlayViewModelChanged(ViewModelBase? value)
    {
        // Retire the previous overlay: transient overlay view models (e.g.
        // ConversationViewModel) subscribe to long-lived services and must detach
        // when they are replaced, or they leak.
        if (_previousOverlay is IOverlayRetireable retired)
        {
            retired.OnRetiredFromOverlay();
        }

        _previousOverlay = value;
        OnPropertyChanged(nameof(IsOverlayVisible));
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (IsOverlayVisible)
        {
            return;
        }

        if (RootTabs.FromIndex(value) is { } viewModelType)
        {
            _navigationService.NavigateToType(viewModelType);
        }
    }

    private void OnCurrentViewModelChanged(object? sender, ViewModelBase? viewModel)
    {
        if (viewModel is null)
        {
            OverlayViewModel = null;
            return;
        }

        int tabIndex = RootTabs.IndexOf(viewModel.GetType());
        if (tabIndex < 0)
        {
            OverlayViewModel = viewModel;
        }
        else
        {
            OverlayViewModel = null;
            SelectedTabIndex = tabIndex;
        }

        RequestPageLoad(viewModel);
    }

    /// <summary>
    /// Asks the page that just became current to load its own data.
    /// </summary>
    /// <remarks>
    /// The shell owns <em>when</em> a page loads and the page owns <em>what</em> that
    /// means, so no view has to call a load method and the same moment applies to a
    /// page whose view is reused and one whose view is recreated.
    /// </remarks>
    private void RequestPageLoad(ViewModelBase viewModel)
    {
        if (viewModel is IPageLoadable loadable)
        {
            _ = LoadPageAsync(loadable);
        }
    }

    private async Task LoadPageAsync(IPageLoadable loadable)
    {
        try
        {
            await loadable.LoadAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Navigation abandoned the load; the next visit asks again.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The {Page} page failed to load.", loadable.GetType().Name);
        }
    }
}
