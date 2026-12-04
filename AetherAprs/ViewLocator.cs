// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;

using AetherAprs.Localization;
using AetherAprs.ViewModels;
using AetherAprs.ViewModels.Components;
using AetherAprs.ViewModels.Pages;
using AetherAprs.Views;
using AetherAprs.Views.Components;
using AetherAprs.Views.Pages;

using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace AetherAprs;

/// <summary>
/// Given a view model, returns the corresponding view if possible.
/// </summary>
public class ViewLocator : IDataTemplate
{
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The control becomes part of the visual tree that the data template builds, and Avalonia disposes it with its parent.")]
    public Control? Build(object? param) => param switch
    {
        MainViewModel => new MainView(),
        HomeViewModel => new HomePage(),
        MessagesViewModel => new MessagesPage(),
        PacketsViewModel => new PacketsPage(),
        PortsViewModel => new PortsPage(),
        SettingsViewModel => new SettingsPage(),
        DynamicBeaconingViewModel => new DynamicBeaconingPage(),
        DownloadOfflineMapViewModel => new DownloadOfflineMapPage(),
        SupportViewModel => new SupportPage(),
        AddEditPortViewModel => new AddEditPortPage(),
        ConversationViewModel => new ConversationPage(),
        MessageTemplatesViewModel => new MessageTemplatesPage(),
        ObjectsViewModel => new ObjectsPage(),
        ObjectEditorViewModel => new ObjectEditorPage(),
        BulletinsViewModel => new BulletinsPage(),
        PacketDetailsViewModel => new PacketDetailsPage(),
        ObjectDetailsViewModel => new ObjectDetailsPage(),
        PortItemViewModel => new PortItemComponent(),
        AprsSymbolPickerViewModel => new AprsSymbolPickerComponent(),
        SymbolSelectorViewModel => new SymbolSelectorComponent(),
        AprsIsFilterBuilderViewModel => new AprsIsFilterBuilderComponent(),
        TuningIndicatorViewModel => new TuningIndicatorComponent(),
        _ => param is null
            ? null
            : new TextBlock { Text = Strings.Format("ViewLocatorMissingView", param.GetType().Name) }
    };

    public bool Match(object? data) => data is ViewModelBase;
}
