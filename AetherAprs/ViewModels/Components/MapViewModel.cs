// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Services.UI;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Mapsui;

namespace AetherAprs.ViewModels.Components;

/// <summary>
/// ViewModel for map UI interactions (zoom, pan, center commands).
/// Map layers are provided by services.
/// </summary>
public partial class MapViewModel(IUserLocationLayerService userLocationLayerService) : ViewModelBase
{
    private readonly IUserLocationLayerService _userLocationLayerService = userLocationLayerService;

    public event EventHandler<MPoint>? CenterOnPointRequested;

    /// <summary>
    /// Raised when the user asks to zoom the map in one level.
    /// </summary>
    public event EventHandler? ZoomInRequested;

    /// <summary>
    /// Raised when the user asks to zoom the map out one level.
    /// </summary>
    public event EventHandler? ZoomOutRequested;

    /// <summary>
    /// Gets or sets whether the map should follow the user's location and bearing.
    /// When enabled, the map automatically centers on the user and rotates based on their direction.
    /// </summary>
    [ObservableProperty]
    public partial bool IsFollowModeEnabled { get; set; }

    /// <summary>
    /// Gets or sets whether the user has manually interacted with the map.
    /// Used to control FAB visibility/opacity.
    /// </summary>
    [ObservableProperty]
    public partial bool HasUserMovedMap { get; set; }

    /// <summary>
    /// The world point the map was last showing, if it has been laid out at least once.
    /// </summary>
    /// <remarks>
    /// The page view is discarded when the operator navigates away, but the map is
    /// part of the operator's session: coming back must show the same place instead
    /// of snapping back to the current position. The view records the viewport here
    /// and restores it when it is created again.
    /// </remarks>
    public MPoint? LastCenterPoint { get; private set; }

    /// <summary>The resolution the map last used, in world units per pixel.</summary>
    public double? LastResolution { get; private set; }

    /// <summary>The rotation, in degrees, the map last used.</summary>
    public double? LastRotation { get; private set; }

    /// <summary>Whether a previous viewport is available to restore.</summary>
    public bool HasSavedViewport => LastCenterPoint is not null && LastResolution is not null;

    /// <summary>
    /// Records the viewport the map is showing so a recreated page can restore it.
    /// </summary>
    /// <param name="viewport">The viewport reported by the navigator.</param>
    public void RememberViewport(Viewport viewport)
    {
        // A viewport without a size is the map before its first layout, not a place
        // the operator chose to look at.
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return;
        }

        LastCenterPoint = new MPoint(viewport.CenterX, viewport.CenterY);
        LastResolution = viewport.Resolution;
        LastRotation = viewport.Rotation;
    }

    /// <summary>
    /// Builds the viewport a recreated map should show, keeping the size it is about
    /// to be laid out with.
    /// </summary>
    /// <param name="current">The navigator's current viewport.</param>
    /// <returns>The viewport to apply, or <see langword="null"/> when nothing was saved.</returns>
    public Viewport? CreateRestoreViewport(Viewport current)
    {
        return HasSavedViewport
            ? current with
            {
                CenterX = LastCenterPoint!.X,
                CenterY = LastCenterPoint.Y,
                Resolution = LastResolution!.Value,
                Rotation = LastRotation ?? 0
            }
            : null;
    }

    [RelayCommand]
    public void CenterOnUser()
    {
        MPoint? mapPoint = _userLocationLayerService.CurrentMapPoint;
        if (mapPoint != null)
        {
            // Enable follow mode and center on user. Centering, zooming and
            // resetting the rotation north are applied as one viewport change by
            // the view, so a separate rotation request is unnecessary and would
            // replace the centering animation.
            IsFollowModeEnabled = true;
            CenterOnPointRequested?.Invoke(this, mapPoint);
        }
    }

    /// <summary>
    /// Called when the user manually pans, zooms, or rotates the map.
    /// Disables follow mode and marks that the user has moved the map.
    /// </summary>
    public void OnUserInteraction()
    {
        IsFollowModeEnabled = false;
        HasUserMovedMap = true;
    }

    [RelayCommand]
    private void ZoomIn() => ZoomInRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ZoomOut() => ZoomOutRequested?.Invoke(this, EventArgs.Empty);
}
