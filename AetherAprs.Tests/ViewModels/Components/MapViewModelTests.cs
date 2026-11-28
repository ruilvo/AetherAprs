// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Services.UI;
using AetherAprs.ViewModels.Components;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.ViewModels.Components;

public sealed class MapViewModelTests
{
    [Fact]
    public void ZoomIn_RaisesZoomInRequested()
    {
        MapViewModel vm = new(Substitute.For<IUserLocationLayerService>());
        int raised = 0;
        vm.ZoomInRequested += (_, _) => raised++;

        vm.ZoomInCommand.Execute(null);

        Assert.Equal(1, raised);
    }

    [Fact]
    public void ZoomOut_RaisesZoomOutRequested()
    {
        MapViewModel vm = new(Substitute.For<IUserLocationLayerService>());
        int raised = 0;
        vm.ZoomOutRequested += (_, _) => raised++;

        vm.ZoomOutCommand.Execute(null);

        Assert.Equal(1, raised);
    }

    [Fact]
    public void CenterOnUser_NoLocation_DoesNotRaise()
    {
        IUserLocationLayerService userLocation = Substitute.For<IUserLocationLayerService>();
        userLocation.CurrentMapPoint.Returns((Mapsui.MPoint?)null);
        MapViewModel vm = new(userLocation);
        int raised = 0;
        vm.CenterOnPointRequested += (_, _) => raised++;

        vm.CenterOnUserCommand.Execute(null);

        Assert.Equal(0, raised);
    }

    [Fact]
    public void RememberViewport_BeforeLayout_IsIgnored()
    {
        MapViewModel vm = new(Substitute.For<IUserLocationLayerService>());

        vm.RememberViewport(new Mapsui.Viewport(centerX: 10, centerY: 20, resolution: 5, rotation: 0, width: 0, height: 0));

        Assert.False(vm.HasSavedViewport);
    }

    [Fact]
    public void CreateRestoreViewport_WithoutSavedViewport_ReturnsNull()
    {
        MapViewModel vm = new(Substitute.For<IUserLocationLayerService>());

        Mapsui.Viewport current = new(centerX: 0, centerY: 0, resolution: 1, rotation: 0, width: 800, height: 600);
        Mapsui.Viewport? restored = vm.CreateRestoreViewport(current);

        Assert.Null(restored);
    }

    [Fact]
    public void CreateRestoreViewport_RestoresTheRememberedPlaceWithTheNewSize()
    {
        MapViewModel vm = new(Substitute.For<IUserLocationLayerService>());
        vm.RememberViewport(new Mapsui.Viewport(centerX: 42, centerY: 24, resolution: 7, rotation: 15, width: 800, height: 600));

        Mapsui.Viewport current = new(centerX: -1, centerY: -1, resolution: 1, rotation: 0, width: 1080, height: 1920);
        Mapsui.Viewport? restored = vm.CreateRestoreViewport(current);

        Assert.NotNull(restored);
        Assert.Equal(42, restored.Value.CenterX);
        Assert.Equal(24, restored.Value.CenterY);
        Assert.Equal(7, restored.Value.Resolution);
        Assert.Equal(15, restored.Value.Rotation);
        // The new layout's size wins: only the place and zoom are remembered.
        Assert.Equal(1080, restored.Value.Width);
        Assert.Equal(1920, restored.Value.Height);
    }

    [Fact]
    public void RememberViewport_KeepsOnlyTheLatestPlace()
    {
        MapViewModel vm = new(Substitute.For<IUserLocationLayerService>());
        vm.RememberViewport(new Mapsui.Viewport(centerX: 1, centerY: 2, resolution: 3, rotation: 0, width: 800, height: 600));
        vm.RememberViewport(new Mapsui.Viewport(centerX: 9, centerY: 8, resolution: 4, rotation: 0, width: 800, height: 600));

        Mapsui.Viewport? restored = vm.CreateRestoreViewport(
            new Mapsui.Viewport(centerX: 0, centerY: 0, resolution: 1, rotation: 0, width: 800, height: 600));

        Assert.NotNull(restored);
        Assert.Equal(9, restored.Value.CenterX);
        Assert.Equal(8, restored.Value.CenterY);
        Assert.Equal(4, restored.Value.Resolution);
    }
}
