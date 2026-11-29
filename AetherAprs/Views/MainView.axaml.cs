// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;

using AetherAprs.ViewModels;

using Avalonia.Controls;

namespace AetherAprs.Views;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();

        // Initialize keyboard insets service when view is loaded
        Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Loaded -= OnLoaded;

        try
        {
            // Keyboard insets are wired through the ViewModel to avoid
            // service-locator use in the view.
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (OperatingSystem.IsAndroid() && topLevel?.InsetsManager is { } insetsManager)
            {
                insetsManager.DisplayEdgeToEdgePreference = true;
            }
            if (DataContext is MainViewModel viewModel && topLevel != null)
            {
                viewModel.InitializeKeyboardInsets(topLevel);
            }
        }
        catch (Exception ex)
        {
            // The insets are optional, but a silent failure hides a platform change;
            // the shell owns the log because a view has no logger of its own.
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.ReportFailure("initialize the keyboard insets", ex);
            }
        }
    }
}
