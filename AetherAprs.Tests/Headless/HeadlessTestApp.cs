// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// The application a headless test runs inside: the same theme, style sheets and
/// <see cref="ViewLocator"/> as <c>App.axaml</c>, with no services started.
/// </summary>
/// <remarks>
/// <para>
/// The locator is the part that makes the host real. Without it a content control
/// bound to a page view model renders the view model's <c>ToString()</c> instead of
/// the page, so a test would assert against a tree that contains no controls at all
/// and pass no matter what the page does.
/// </para>
/// <para>
/// Services are deliberately absent: a test that needs the container builds the real
/// one through <c>ServiceProviderFactory</c> and supplies the view models itself, so a
/// view can be exercised without a database.
/// </para>
/// </remarks>
public sealed class HeadlessTestApp : Application
{
    private const string StylesXaml = """
        <Styles xmlns="https://github.com/avaloniaui"
                xmlns:themes="clr-namespace:Material.Styles.Themes;assembly=Material.Styles"
                xmlns:dialogHost="clr-namespace:DialogHostAvalonia;assembly=DialogHost.Avalonia"
                xmlns:materialIcons="clr-namespace:Material.Icons.Avalonia;assembly=Material.Icons.Avalonia">
          <themes:MaterialTheme BaseTheme="Light" PrimaryColor="Green" SecondaryColor="Teal" />
          <dialogHost:DialogHostStyles />
          <materialIcons:MaterialIconStyles />
          <StyleInclude Source="avares://AetherAprs/Styles/PageStyles.axaml" />
          <StyleInclude Source="avares://AetherAprs/Styles/CardStyles.axaml" />
          <StyleInclude Source="avares://AetherAprs/Styles/SnackbarStyles.axaml" />
        </Styles>
        """;

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });

    public override void Initialize()
    {
        Styles.Add((IStyle)AvaloniaRuntimeXamlLoader.Load(StylesXaml));

        // Same routing table App.axaml installs, so a page view model resolves to its
        // page here exactly as it does on a device.
        DataTemplates.Add(new ViewLocator());
    }
}
