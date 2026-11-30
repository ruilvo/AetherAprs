// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using System.Threading.Tasks;

using AetherAprs.ViewModels.Components;
using AetherAprs.Views.Components;

using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

using DialogHostAvalonia;

using Xunit;

namespace AetherAprs.Tests.Headless;

public sealed class DialogLayoutTests
{
    private const string HostIdentifier = "MainDialogHost";

    [Fact]
    public async Task TemplateEditDialog_InAShortWindow_StaysInsideItAndScrollsToReachEveryField()
    {
        await HeadlessUi.RunAsync(() =>
        {
            const double windowHeight = 260;
            MessageTemplateEditViewModel viewModel = new();
            viewModel.Initialize(null, []);
            DialogHost host = new() { Identifier = HostIdentifier, Content = new Border() };
            Window window = new() { Width = 360, Height = windowHeight, Content = host };
            window.Show();
            HeadlessUi.Settle();

            _ = DialogHost.Show(new MessageTemplateEditDialogComponent { DataContext = viewModel }, HostIdentifier);
            HeadlessUi.Settle();
            window.UpdateLayout();
            HeadlessUi.Settle();
            window.UpdateLayout();

            MessageTemplateEditDialogComponent dialog = window.GetVisualDescendants()
                .OfType<MessageTemplateEditDialogComponent>()
                .Single();
            ScrollViewer? scroller = dialog.Content as ScrollViewer;
            Assert.NotNull(scroller);
            Point bottomLeft = dialog.TranslatePoint(new Point(0, dialog.Bounds.Height), window)!.Value;

            Assert.True(bottomLeft.Y <= windowHeight, $"The dialog ends at {bottomLeft.Y}, below the {windowHeight} high window.");
            Assert.True(
                scroller.Extent.Height > scroller.Viewport.Height,
                $"The content fits without scrolling (extent {scroller.Extent.Height}, viewport {scroller.Viewport.Height}), so this window is not exercising the scroll path.");

            scroller.ScrollToEnd();
            HeadlessUi.Settle();
            Button save = dialog.GetVisualDescendants().OfType<Button>().Last();
            Rect saveBounds = new(save.TranslatePoint(default, window)!.Value, save.Bounds.Size);

            Assert.True(saveBounds.Bottom <= windowHeight, "After scrolling to the end the Save button is still off screen.");
        }, TestContext.Current.CancellationToken);
    }
}
