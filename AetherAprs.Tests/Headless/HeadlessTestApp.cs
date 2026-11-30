// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Minimal application for rendering the shipped views without the production container:
/// it carries the same theme and style sheets as <c>App.axaml</c> but starts none of the
/// services, so a view can be laid out in a small window and measured.
/// </summary>
public sealed class HeadlessTestApp : Application
{
    private const string StylesXaml = """
        <Styles xmlns="https://github.com/avaloniaui"
                xmlns:themes="clr-namespace:Material.Styles.Themes;assembly=Material.Styles"
                xmlns:dialogHost="clr-namespace:DialogHostAvalonia;assembly=DialogHost.Avalonia">
          <themes:MaterialTheme BaseTheme="Light" PrimaryColor="Green" SecondaryColor="Teal" />
          <dialogHost:DialogHostStyles />
          <StyleInclude Source="avares://AetherAprs/Styles/PageStyles.axaml" />
          <StyleInclude Source="avares://AetherAprs/Styles/CardStyles.axaml" />
          <StyleInclude Source="avares://AetherAprs/Styles/SnackbarStyles.axaml" />
        </Styles>
        """;

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });

    public override void Initialize() => Styles.Add((IStyle)AvaloniaRuntimeXamlLoader.Load(StylesXaml));
}
