// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models;

using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;
using Mapsui.Projections;
using Mapsui.Styles;

using Microsoft.Extensions.Logging;

using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Utilities;

namespace AetherAprs.Services.UI;

/// <summary>
/// Service that provides a map layer for displaying the user's current location.
/// </summary>
public interface IUserLocationLayerService : IDisposable
{
    /// <summary>
    /// Gets the map layer containing the user location marker.
    /// </summary>
    ILayer Layer { get; }

    /// <summary>
    /// Gets the current user location in map coordinates, or null if not set.
    /// </summary>
    MPoint? CurrentMapPoint { get; }

    /// <summary>
    /// Updates the user location marker on the map.
    /// </summary>
    void UpdateLocation(LocationData? location);

    /// <summary>
    /// Records the viewport scale so the heading arrow keeps a constant size on screen.
    /// </summary>
    /// <param name="resolution">World units per pixel reported by the navigator.</param>
    void SetResolution(double resolution);
}

/// <summary>
/// Implementation of user location layer service.
/// </summary>
public sealed class UserLocationLayerService : IUserLocationLayerService
{
    /// <summary>Length of the heading arrow from the marker centre, in screen pixels.</summary>
    private const double ArrowLengthPixels = 16;

    /// <summary>Half-width of the heading arrow at its base, in screen pixels.</summary>
    private const double ArrowHalfWidthPixels = 7;

    /// <summary>
    /// A scale change smaller than this does not redraw the marker, so a pinch gesture
    /// does not rebuild two features per frame.
    /// </summary>
    private const double ResolutionChangeThreshold = 0.05;

    private readonly ILogger<UserLocationLayerService> _logger;
    private readonly WritableLayer _layer;
    private LocationData? _lastLocation;
    private double _resolution = double.NaN;
    private bool _disposed;

    public ILayer Layer => _layer;
    public MPoint? CurrentMapPoint { get; private set; }

    public UserLocationLayerService(ILogger<UserLocationLayerService> logger)
    {
        _logger = logger;
        _layer = new WritableLayer
        {
            Name = "User Location",
            Style = null
        };
    }

    public void UpdateLocation(LocationData? location)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (location == null)
        {
            return;
        }

        _lastLocation = location;
        Render(location);
    }

    /// <summary>
    /// Re-renders the marker at the new scale. The heading arrow is a world-space
    /// polygon, so its size has to be derived from the viewport: a fixed size in map
    /// units is invisible when zoomed out and larger than the screen when zoomed in.
    /// </summary>
    /// <param name="resolution">World units per pixel reported by the navigator.</param>
    public void SetResolution(double resolution)
    {
        if (_disposed || resolution <= 0 || !double.IsFinite(resolution))
        {
            return;
        }

        if (double.IsFinite(_resolution) &&
            Math.Abs(resolution - _resolution) / _resolution < ResolutionChangeThreshold)
        {
            return;
        }

        _resolution = resolution;

        if (_lastLocation is { } location)
        {
            Render(location);
        }
    }

    private void Render(LocationData location)
    {
        (double x, double y) = SphericalMercator.FromLonLat(location.Location.Longitude, location.Location.Latitude);
        MPoint mapPoint = new(x, y);
        CurrentMapPoint = mapPoint;

        _layer.Clear();

        // Draw base circle for location
        SymbolStyle locationStyle = new()
        {
            SymbolScale = 0.5,
            Fill = new Brush(Color.FromArgb(150, 0, 122, 255)),
            Outline = new Pen(Color.White, 2)
        };

        PointFeature locationFeature = new(mapPoint)
        {
            Styles = [locationStyle]
        };
        _layer.Add(locationFeature);

        // Draw directional indicator if bearing is available. Until the first layout
        // reports a scale there is no honest size for it, so the marker stays a dot.
        if (location.Bearing.HasValue && double.IsFinite(_resolution))
        {
            GeometryFeature directionArrow = CreateDirectionArrow(mapPoint, location.Bearing.Value, _resolution);
            _layer.Add(directionArrow);
        }

        _layer.DataHasChanged();

        _logger.LogDebug("User location updated on map.");
    }

    private static GeometryFeature CreateDirectionArrow(MPoint center, double bearingDegrees, double unitsPerPixel)
    {
        // The triangle points north (0 degrees) before it is rotated, and its size is
        // expressed in pixels so it looks the same at every zoom level.
        double arrowLength = ArrowLengthPixels * unitsPerPixel;
        double arrowHalfWidth = ArrowHalfWidthPixels * unitsPerPixel;

        Coordinate[] vertices =
        [
            new Coordinate(center.X, center.Y + arrowLength), // tip (north)
            new Coordinate(center.X - arrowHalfWidth, center.Y - arrowLength / 2), // left base
            new Coordinate(center.X + arrowHalfWidth, center.Y - arrowLength / 2), // right base
            new Coordinate(center.X, center.Y + arrowLength) // close the ring
        ];

        // Create polygon
        GeometryFactory geometryFactory = new();
        LinearRing shell = geometryFactory.CreateLinearRing(vertices);
        Polygon polygon = geometryFactory.CreatePolygon(shell);

        // Rotate the polygon based on bearing
        // Mapsui uses counter-clockwise rotation, bearing is clockwise from north
        double rotationRadians = bearingDegrees * Math.PI / 180.0;
        AffineTransformation transform = new();
        transform.Rotate(rotationRadians, center.X, center.Y);
        Polygon rotatedPolygon = (Polygon)transform.Transform(polygon);

        VectorStyle arrowStyle = new()
        {
            Fill = new Brush(Color.FromArgb(200, 255, 255, 255)),
            Outline = new Pen(Color.FromArgb(255, 0, 122, 255), 2)
        };

        GeometryFeature arrowFeature = new()
        {
            Geometry = rotatedPolygon,
            Styles = [arrowStyle]
        };

        return arrowFeature;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lastLocation = null;
        _layer.Clear();
    }
}
