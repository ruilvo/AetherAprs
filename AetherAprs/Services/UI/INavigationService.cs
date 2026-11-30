// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.ViewModels;

namespace AetherAprs.Services.UI;

/// <summary>
/// The single way a view model moves the application to another page.
/// </summary>
/// <remarks>
/// A page never names an instance. It names a destination and, when that page needs
/// something to show, the initialiser that fills it in. The service resolves the view
/// model from the container, runs the initialiser and owns the back stack, so a page
/// cannot push an uninitialised, duplicated or foreign view model.
/// </remarks>
public interface INavigationService
{
    ViewModelBase? CurrentViewModel { get; }

    event EventHandler<ViewModelBase?>? CurrentViewModelChanged;

    /// <summary>
    /// Navigates to a page that needs no input, such as a root tab.
    /// </summary>
    /// <typeparam name="TViewModel">The page to show.</typeparam>
    void NavigateTo<TViewModel>()
        where TViewModel : ViewModelBase;

    /// <summary>
    /// Navigates to a page that is built for a specific subject, such as the details
    /// of one station or one port.
    /// </summary>
    /// <typeparam name="TViewModel">The page to show.</typeparam>
    /// <param name="initialize">
    /// Fills the resolved page in before it becomes current. It runs exactly once, so
    /// the page is never shown without the subject it was opened for.
    /// </param>
    void NavigateTo<TViewModel>(Action<TViewModel> initialize)
        where TViewModel : ViewModelBase;

    /// <summary>
    /// Navigates to a page that the container resolves.
    /// </summary>
    /// <param name="viewModelType">The page type.</param>
    void NavigateToType(Type viewModelType);

    bool CanGoBack { get; }

    void GoBack();

    event EventHandler? RequestAppExit;
}
