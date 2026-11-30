// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.ViewModels.Components;

using Avalonia;
using Avalonia.Controls;

using DialogHostAvalonia;

namespace AetherAprs.Views.Components;

public partial class AprsSymbolPickerComponent : UserControl
{
    public static readonly StyledProperty<string> TableCharacterProperty =
        AvaloniaProperty.Register<AprsSymbolPickerComponent, string>(nameof(TableCharacter), "/");

    public static readonly StyledProperty<string> CodeCharacterProperty =
        AvaloniaProperty.Register<AprsSymbolPickerComponent, string>(nameof(CodeCharacter), "[");

    public static readonly StyledProperty<string?> OverlayCharacterProperty =
        AvaloniaProperty.Register<AprsSymbolPickerComponent, string?>(nameof(OverlayCharacter));

    private AprsSymbolPickerViewModel? _currentViewModel;

    public string TableCharacter
    {
        get => GetValue(TableCharacterProperty);
        set => SetValue(TableCharacterProperty, value);
    }

    public string CodeCharacter
    {
        get => GetValue(CodeCharacterProperty);
        set => SetValue(CodeCharacterProperty, value);
    }

    public string? OverlayCharacter
    {
        get => GetValue(OverlayCharacterProperty);
        set => SetValue(OverlayCharacterProperty, value);
    }

    public AprsSymbolPickerComponent()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        // Unsubscribe from old ViewModel to prevent memory leak
        if (_currentViewModel != null)
        {
            _currentViewModel.OpenSymbolSelectorRequested -= OnOpenSymbolSelectorRequested;
            _currentViewModel.OpenOverlaySelectorRequested -= OnOpenOverlaySelectorRequested;
            _currentViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (DataContext is AprsSymbolPickerViewModel viewModel)
        {
            _currentViewModel = viewModel;

            // Sync property values FROM ViewModel to View (not the other way around)
            // The ViewModel is the source of truth, already initialized by parent
            TableCharacter = viewModel.TableCharacter;
            CodeCharacter = viewModel.CodeCharacter;
            OverlayCharacter = viewModel.OverlayCharacter;

            // Subscribe to ViewModel events
            viewModel.OpenSymbolSelectorRequested += OnOpenSymbolSelectorRequested;
            viewModel.OpenOverlaySelectorRequested += OnOpenOverlaySelectorRequested;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
        else
        {
            _currentViewModel = null;
        }
    }

    private void OnViewModelPropertyChanged(object? s, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (_currentViewModel == null)
        {
            return;
        }

        if (args.PropertyName == nameof(AprsSymbolPickerViewModel.TableCharacter))
        {
            TableCharacter = _currentViewModel.TableCharacter;
        }
        else if (args.PropertyName == nameof(AprsSymbolPickerViewModel.CodeCharacter))
        {
            CodeCharacter = _currentViewModel.CodeCharacter;
        }
        else if (args.PropertyName == nameof(AprsSymbolPickerViewModel.OverlayCharacter))
        {
            OverlayCharacter = _currentViewModel.OverlayCharacter;
        }
    }

    private async void OnOpenSymbolSelectorRequested(object? sender, EventArgs e)
    {
        // The view model is captured before the dialog is awaited. Reading DataContext
        // after it resumes is what turned a dialog failure into a fatal cross-thread
        // crash: the catch block reached for it from wherever the continuation landed.
        if (DataContext is not AprsSymbolPickerViewModel viewModel || viewModel.SymbolSelectorViewModel == null)
        {
            return;
        }

        SymbolSelectorViewModel selectorViewModel = viewModel.SymbolSelectorViewModel;
        SymbolSelectorComponent view = new() { DataContext = selectorViewModel };

        // Subscribe to symbol selected event to close dialog
        static void OnSymbolSelected(object? s, EventArgs args) => DialogHost.Close("MainDialogHost");

        static void OnCancelRequested(object? s, EventArgs args) => DialogHost.Close("MainDialogHost", false);

        selectorViewModel.SymbolSelected += OnSymbolSelected;
        view.CancelRequested += OnCancelRequested;

        try
        {
            // The selection is written back into a bound picker, so the continuation has
            // to stay on the thread that opened the dialog.
            await DialogHost.Show(view, "MainDialogHost").ConfigureAwait(true);

            // Apply selection after dialog closes (whether by selection or back button)
            if (selectorViewModel.IsSelected)
            {
                viewModel.ApplyBaseSymbolSelection();
            }
        }
        catch (Exception ex)
        {
            viewModel.ReportDialogError("show symbol selector", ex);
        }
        finally
        {
            selectorViewModel.SymbolSelected -= OnSymbolSelected;
            view.CancelRequested -= OnCancelRequested;
        }
    }

    private async void OnOpenOverlaySelectorRequested(object? sender, EventArgs e)
    {
        // See OnOpenSymbolSelectorRequested: the view model is captured before the
        // await so neither the continuation nor the catch reads DataContext off-thread.
        if (DataContext is not AprsSymbolPickerViewModel viewModel || viewModel.OverlaySelectorViewModel == null)
        {
            return;
        }

        SymbolSelectorViewModel selectorViewModel = viewModel.OverlaySelectorViewModel;
        SymbolSelectorComponent view = new() { DataContext = selectorViewModel };

        // Subscribe to symbol selected event to close dialog
        static void OnSymbolSelected(object? s, EventArgs args) => DialogHost.Close("MainDialogHost");

        static void OnCancelRequested(object? s, EventArgs args) => DialogHost.Close("MainDialogHost", false);

        selectorViewModel.SymbolSelected += OnSymbolSelected;
        view.CancelRequested += OnCancelRequested;

        try
        {
            await DialogHost.Show(view, "MainDialogHost").ConfigureAwait(true);

            // Apply selection after dialog closes (whether by selection or back button)
            if (selectorViewModel.IsSelected)
            {
                viewModel.ApplyOverlaySelection();
            }
        }
        catch (Exception ex)
        {
            viewModel.ReportDialogError("show overlay selector", ex);
        }
        finally
        {
            selectorViewModel.SymbolSelected -= OnSymbolSelected;
            view.CancelRequested -= OnCancelRequested;
        }
    }
}
