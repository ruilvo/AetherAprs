// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.ViewModels;
using AetherAprs.ViewModels.Pages;

using Microsoft.Extensions.DependencyInjection;

namespace AetherAprs.Services.UI;

public class NavigationService(IServiceProvider serviceProvider) : INavigationService
{
    private readonly Stack<ViewModelBase> _navigationStack = new();

    public ViewModelBase? CurrentViewModel
    {
        get;
        private set
        {
            if (field != value)
            {
                field = value;
                CurrentViewModelChanged?.Invoke(this, field);
            }
        }
    }

    public event EventHandler<ViewModelBase?>? CurrentViewModelChanged;
    public event EventHandler? RequestAppExit;

    public void NavigateTo<TViewModel>()
        where TViewModel : ViewModelBase =>
        Show(serviceProvider.GetRequiredService<TViewModel>());

    public void NavigateTo<TViewModel>(Action<TViewModel> initialize)
        where TViewModel : ViewModelBase
    {
        ArgumentNullException.ThrowIfNull(initialize);

        // The page is filled in before it is shown, so a destination that needs a
        // subject can never become current without one.
        TViewModel viewModel = serviceProvider.GetRequiredService<TViewModel>();
        initialize(viewModel);
        Show(viewModel);
    }

    public void NavigateToType(Type viewModelType)
    {
        ArgumentNullException.ThrowIfNull(viewModelType);
        Show((ViewModelBase)serviceProvider.GetRequiredService(viewModelType));
    }

    private void Show(ViewModelBase viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        if (IsRootTab(viewModel))
        {
            _navigationStack.Clear();
            CurrentViewModel = viewModel;
            return;
        }

        if (CurrentViewModel != null && !ReferenceEquals(CurrentViewModel, viewModel))
        {
            _navigationStack.Push(CurrentViewModel);
        }

        CurrentViewModel = viewModel;
    }

    /// <remarks>
    /// Back from a tab that is not Home returns to Home, so the gesture never does
    /// nothing on a root page; only Home's back exits the application.
    /// </remarks>
    public bool CanGoBack =>
        _navigationStack.Count > 0 || CurrentViewModel?.GetType() != typeof(HomeViewModel);

    public void GoBack()
    {
        if (_navigationStack.Count > 0)
        {
            CurrentViewModel = _navigationStack.Pop();
            return;
        }

        if (CurrentViewModel?.GetType() != typeof(HomeViewModel))
        {
            CurrentViewModel = serviceProvider.GetRequiredService<HomeViewModel>();
            return;
        }

        RequestAppExit?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsRootTab(ViewModelBase viewModel) =>
        RootTabs.Contains(viewModel.GetType());
}
