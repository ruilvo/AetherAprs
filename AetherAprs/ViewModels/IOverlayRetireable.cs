// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.ViewModels;

/// <summary>
/// Implemented by transient overlay view models that must release event subscriptions
/// when they are removed from the overlay.
/// </summary>
public interface IOverlayRetireable
{
    /// <summary>
    /// Detaches from every service the overlay subscribed to.
    /// </summary>
    void OnRetiredFromOverlay();
}
