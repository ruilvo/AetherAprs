// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.ViewModels.Pages;

namespace AetherAprs.ViewModels;

/// <summary>
/// The pages the tab bar shows, in display order.
/// </summary>
/// <remarks>
/// The shell maps a tab index to a page and the navigation service recognises a root
/// page by membership in this table, so both read the same list and a new tab is one
/// entry rather than three.
/// </remarks>
public static class RootTabs
{
    private static readonly Type[] PageTypes =
    [
        typeof(HomeViewModel),
        typeof(MessagesViewModel),
        typeof(PacketsViewModel),
        typeof(PortsViewModel),
        typeof(SettingsViewModel),
    ];

    /// <summary>
    /// Returns the page shown at <paramref name="index"/>.
    /// </summary>
    /// <param name="index">The tab index.</param>
    /// <returns>The page type, or <see langword="null"/> when the index is not a tab.</returns>
    public static Type? FromIndex(int index) =>
        index >= 0 && index < PageTypes.Length ? PageTypes[index] : null;

    /// <summary>
    /// Returns the tab index a page is shown at.
    /// </summary>
    /// <param name="viewModelType">The page type.</param>
    /// <returns>The tab index, or -1 when the type is not a tab.</returns>
    public static int IndexOf(Type viewModelType) => Array.IndexOf(PageTypes, viewModelType);

    /// <summary>
    /// Reports whether <paramref name="viewModelType"/> is one of the tabs.
    /// </summary>
    /// <param name="viewModelType">The page type.</param>
    public static bool Contains(Type viewModelType) => IndexOf(viewModelType) >= 0;
}
