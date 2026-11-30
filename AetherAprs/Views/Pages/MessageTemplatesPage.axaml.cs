// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading.Tasks;

using AetherAprs.Configuration.Settings;
using AetherAprs.ViewModels.Components;
using AetherAprs.ViewModels.Pages;
using AetherAprs.Views.Components;

using Avalonia.Controls;
using Avalonia.Input;

using DialogHostAvalonia;

namespace AetherAprs.Views.Pages;

public partial class MessageTemplatesPage : UserControl
{
    private MessageTemplatesViewModel? _currentViewModel;

    public MessageTemplatesPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        KeyDown += OnKeyDown;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is MessageTemplatesViewModel viewModel)
        {
            if (viewModel.CloseCommand.CanExecute(null))
            {
                viewModel.CloseCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachViewModel();

        _currentViewModel = DataContext as MessageTemplatesViewModel;

        if (_currentViewModel != null)
        {
            _currentViewModel.AddRequested += OnAddRequested;
            _currentViewModel.EditRequested += OnEditRequested;
        }
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        DetachViewModel();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// Releases the handlers this page took. The page model is shared, so leaving them
    /// attached would keep every page instance it reported to alive.
    /// </summary>
    private void DetachViewModel()
    {
        if (_currentViewModel is null)
        {
            return;
        }

        _currentViewModel.AddRequested -= OnAddRequested;
        _currentViewModel.EditRequested -= OnEditRequested;
        _currentViewModel = null;
    }

    private async void OnAddRequested(object? sender, MessageTemplate? template)
    {
        if (_currentViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            await ShowEditorAsync(viewModel, viewModel.CreateEditViewModel(null), originalName: null).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // An unhandled exception in an async void handler would crash the app, and
            // the view has no logger of its own: the page model owns the report.
            viewModel.ReportFailure("add", ex);
        }
    }

    private async void OnEditRequested(object? sender, MessageTemplate template)
    {
        if (_currentViewModel is not { } viewModel)
        {
            return;
        }

        // Capture the original name before the edit view model mutates the template.
        string originalName = template.Name;

        try
        {
            await ShowEditorAsync(viewModel, viewModel.CreateEditViewModel(template), originalName).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            viewModel.ReportFailure("edit", ex);
        }
    }

    private static async Task ShowEditorAsync(
        MessageTemplatesViewModel viewModel,
        MessageTemplateEditViewModel editViewModel,
        string? originalName)
    {
        // The dialog and the saves that follow it update the template list, which the
        // page renders: the continuation must stay on the thread that opened it.
        object? result = await DialogHost.Show(
            new MessageTemplateEditDialogComponent { DataContext = editViewModel }, "MainDialogHost").ConfigureAwait(true);

        if (result is not MessageTemplate template)
        {
            return;
        }

        if (originalName is null)
        {
            await viewModel.AddTemplateAsync(template).ConfigureAwait(true);
        }
        else
        {
            await viewModel.UpdateTemplateAsync(originalName, template).ConfigureAwait(true);
        }
    }
}
