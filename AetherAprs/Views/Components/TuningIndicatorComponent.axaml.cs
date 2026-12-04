// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.ComponentModel;

using AetherAprs.ViewModels.Components;

using Avalonia.Controls;
using Avalonia.Media;

namespace AetherAprs.Views.Components;

/// <summary>
/// The two-axis mark/space tuning indicator (ADR-0016). The numeric readout and the status
/// line are bound; the crosshair's translation is placed here so the view model stays free
/// of Avalonia types and no value converter is needed.
/// </summary>
public partial class TuningIndicatorComponent : UserControl
{
    /// <summary>How far the marker may travel from the centre, in pixels.</summary>
    private const double MarkerTravel = 80.0;

    public TuningIndicatorComponent()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private TranslateTransform MarkerTransform =>
        CrosshairMarker.RenderTransform as TranslateTransform ?? EnsureTransform();

    private TranslateTransform EnsureTransform()
    {
        TranslateTransform transform = new();
        CrosshairMarker.RenderTransform = transform;
        return transform;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is INotifyPropertyChanged notify)
        {
            notify.PropertyChanged += OnViewModelPropertyChanged;
        }

        UpdateCrosshair();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TuningIndicatorViewModel.HorizontalPosition)
            or nameof(TuningIndicatorViewModel.VerticalPosition))
        {
            UpdateCrosshair();
        }
    }

    private void UpdateCrosshair()
    {
        if (DataContext is not TuningIndicatorViewModel viewModel)
        {
            return;
        }

        TranslateTransform transform = MarkerTransform;
        transform.X = viewModel.HorizontalPosition * MarkerTravel;
        transform.Y = viewModel.VerticalPosition * MarkerTravel;
    }
}
