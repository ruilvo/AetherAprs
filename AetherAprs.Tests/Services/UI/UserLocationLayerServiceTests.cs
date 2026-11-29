// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

using AetherAprs.Models;
using AetherAprs.Services.UI;

using Geo;

using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

using NTSGeometry = NetTopologySuite.Geometries.Geometry;

namespace AetherAprs.Tests.Services.UI;

public sealed class UserLocationLayerServiceTests
{
    private static LocationData CreateLocation(double? bearing) => new()
    {
        Location = new Coordinate(38.7223, -9.1393),
        Accuracy = 10,
        Timestamp = DateTimeOffset.UtcNow,
        Bearing = bearing
    };

    private static List<IFeature> Features(IUserLocationLayerService service) =>
        [.. ((WritableLayer)service.Layer).GetFeatures()];

    [Fact]
    public void UpdateLocation_WithoutAKnownScale_DrawsOnlyTheMarker()
    {
        using UserLocationLayerService service = new(NullLogger<UserLocationLayerService>.Instance);

        service.UpdateLocation(CreateLocation(bearing: 90));

        // The arrow is a world-space polygon, so without a resolution there is no
        // honest size for it and the marker stays a dot.
        Assert.Single(Features(service));
    }

    [Fact]
    public void SetResolution_AfterALocation_AddsTheHeadingArrow()
    {
        using UserLocationLayerService service = new(NullLogger<UserLocationLayerService>.Instance);

        service.UpdateLocation(CreateLocation(bearing: 90));
        service.SetResolution(100);

        Assert.Equal(2, Features(service).Count);
    }

    [Fact]
    public void SetResolution_WithoutABearing_KeepsTheMarkerOnly()
    {
        using UserLocationLayerService service = new(NullLogger<UserLocationLayerService>.Instance);

        service.UpdateLocation(CreateLocation(bearing: null));
        service.SetResolution(100);

        Assert.Single(Features(service));
    }

    [Fact]
    public void SetResolution_ScalesTheArrowWithTheViewport()
    {
        using UserLocationLayerService service = new(NullLogger<UserLocationLayerService>.Instance);
        service.UpdateLocation(CreateLocation(bearing: 0));

        service.SetResolution(100);
        double coarse = ArrowWidth(service);

        service.SetResolution(400);
        double fine = ArrowWidth(service);

        // Four times the units per pixel is four times the world-space size, which is
        // what keeps the arrow the same size on screen.
        Assert.Equal(4, fine / coarse, precision: 3);
    }

    [Fact]
    public void SetResolution_BelowTheThreshold_KeepsTheExistingFeature()
    {
        using UserLocationLayerService service = new(NullLogger<UserLocationLayerService>.Instance);
        service.UpdateLocation(CreateLocation(bearing: 0));
        service.SetResolution(100);

        List<IFeature> before = Features(service);
        service.SetResolution(102);

        List<IFeature> after = Features(service);
        Assert.Same(before[0], after[0]);
        Assert.Same(before[1], after[1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void SetResolution_IgnoresAnUnusableScale(double resolution)
    {
        using UserLocationLayerService service = new(NullLogger<UserLocationLayerService>.Instance);
        service.UpdateLocation(CreateLocation(bearing: 0));

        service.SetResolution(resolution);

        Assert.Single(Features(service));
    }

    [Fact]
    public void UpdateLocation_AfterDispose_Throws()
    {
        UserLocationLayerService service = new(NullLogger<UserLocationLayerService>.Instance);
        service.Dispose();

        Assert.Throws<ObjectDisposedException>(() => service.UpdateLocation(CreateLocation(bearing: 0)));
    }

    [Fact]
    public void SetResolution_AfterDispose_DoesNothing()
    {
        UserLocationLayerService service = new(NullLogger<UserLocationLayerService>.Instance);
        service.UpdateLocation(CreateLocation(bearing: 0));
        service.Dispose();

        service.SetResolution(100);

        Assert.Empty(Features(service));
    }

    private static double ArrowWidth(IUserLocationLayerService service)
    {
        GeometryFeature arrow = Assert.Single(Features(service).OfType<GeometryFeature>());
        NTSGeometry geometry = arrow.Geometry
            ?? throw new InvalidOperationException("The arrow feature has no geometry.");
        return geometry.EnvelopeInternal.Width;
    }
}
