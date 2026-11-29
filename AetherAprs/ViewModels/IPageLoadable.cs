// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading;
using System.Threading.Tasks;

namespace AetherAprs.ViewModels;

/// <summary>
/// Implemented by a page view model that fetches its own data when the shell shows it.
/// </summary>
/// <remarks>
/// The shell owns <em>when</em> a page loads: it calls this method every time the view
/// model becomes the current one, and the view model owns <em>what</em> that means. A
/// view therefore holds no load call, and a page whose view is recreated and a page
/// whose view is reused both refresh at the same moment.
/// </remarks>
public interface IPageLoadable
{
    /// <summary>
    /// Loads or refreshes everything the page shows.
    /// </summary>
    /// <param name="cancellationToken">Cancels a load abandoned by navigation.</param>
    Task LoadAsync(CancellationToken cancellationToken = default);
}
