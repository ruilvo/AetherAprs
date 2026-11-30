// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Services.UI;
using AetherAprs.ViewModels;

namespace AetherAprs.Tests.Helpers;

/// <summary>
/// Records what a view model asked the navigation service for, without building a
/// container: the request is the destination type plus the initialiser the page
/// supplied, which is exactly the contract the service owns.
/// </summary>
public sealed class RecordingNavigationService : INavigationService
{
    private readonly List<NavigationRequest> _navigations = [];

    public event EventHandler<ViewModelBase?>? CurrentViewModelChanged;

    public event EventHandler? RequestAppExit;

    public ViewModelBase? CurrentViewModel { get; private set; }

    public bool CanGoBack { get; private set; }

    /// <summary>
    /// Gets the requests in the order the pages made them.
    /// </summary>
    public IReadOnlyList<NavigationRequest> Navigations => _navigations;

    /// <summary>
    /// Gets the destination the last page asked for.
    /// </summary>
    public Type? LastDestination => _navigations.Count == 0 ? null : _navigations[^1].Destination;

    public void NavigateTo<TViewModel>()
        where TViewModel : ViewModelBase => Record(typeof(TViewModel), null);

    public void NavigateTo<TViewModel>(Action<TViewModel> initialize)
        where TViewModel : ViewModelBase
    {
        ArgumentNullException.ThrowIfNull(initialize);
        Record(typeof(TViewModel), initialize);
    }

    public void NavigateToType(Type viewModelType)
    {
        ArgumentNullException.ThrowIfNull(viewModelType);
        Record(viewModelType, null);
    }

    public void GoBack()
    {
        CanGoBack = false;
        RaiseCurrentViewModelChanged(null);
    }

    /// <summary>
    /// Raises the application-exit request the same way the real service does when
    /// there is nothing left to go back to.
    /// </summary>
    public void RaiseRequestAppExit() => RequestAppExit?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Runs the initialiser recorded for <paramref name="viewModel"/>, which is how a
    /// test observes that the page handed the destination its argument.
    /// </summary>
    /// <typeparam name="TViewModel">The destination the page named.</typeparam>
    /// <param name="viewModel">The instance the container would have resolved.</param>
    public void InitializeRecorded<TViewModel>(TViewModel viewModel)
        where TViewModel : ViewModelBase
    {
        NavigationRequest request = _navigations[^1];
        ((Action<TViewModel>?)request.Initialize)?.Invoke(viewModel);
    }

    private void Record(Type destination, Delegate? initialize)
    {
        _navigations.Add(new NavigationRequest(destination, initialize));
        CanGoBack = true;
        RaiseCurrentViewModelChanged(null);
    }

    private void RaiseCurrentViewModelChanged(ViewModelBase? viewModel)
    {
        CurrentViewModel = viewModel;
        CurrentViewModelChanged?.Invoke(this, viewModel);
    }

    /// <summary>One navigation request a page made.</summary>
    /// <param name="Destination">The view model type the page named.</param>
    /// <param name="Initialize">The initialiser the page supplied, if any.</param>
    public sealed record NavigationRequest(Type Destination, Delegate? Initialize);
}
