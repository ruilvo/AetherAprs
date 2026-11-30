// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;

using Xunit;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Guards the dialogs that contain text fields. The test project has no Avalonia
/// headless host, so these read the shipped AXAML: a dialog that is neither
/// scrollable nor kept above the soft keyboard leaves the field being typed into
/// hidden behind the keyboard.
/// </summary>
public sealed class DialogKeyboardTests
{
    private static readonly string ViewsRoot = Path.Combine(
        SourceScanner.FindRepositoryRoot(), "AetherAprs", "Views");

    [Fact]
    public void EveryDialogComponentScrollsItsContent()
    {
        string[] dialogs = [.. Directory.EnumerateFiles(
            Path.Combine(ViewsRoot, "Components"),
            "*Dialog*Component.axaml")];

        Assert.NotEmpty(dialogs);

        foreach (string dialog in dialogs)
        {
            string text = File.ReadAllText(dialog);

            Assert.True(
                text.Contains("<ScrollViewer", StringComparison.Ordinal),
                $"{Path.GetFileName(dialog)} must wrap its content in a ScrollViewer so a field covered by the keyboard can scroll into view.");
        }
    }

    [Fact]
    public void TheDialogHostIsInsetByTheSoftKeyboard()
    {
        string main = File.ReadAllText(Path.Combine(ViewsRoot, "MainView.axaml"));
        int hostStart = main.IndexOf("<dialogHost:DialogHost", StringComparison.Ordinal);
        int hostContent = main.IndexOf("<controls:SnackbarHost", StringComparison.Ordinal);

        Assert.True(hostStart >= 0 && hostContent > hostStart, "MainView must declare the dialog host around the shell.");

        // Dialogs render in the host's own overlay, so the inset has to be applied to
        // the host itself; a behavior on a child of the host never reaches them.
        string hostDeclaration = main[hostStart..hostContent];
        Assert.Contains("KeyboardInsetsBehavior", hostDeclaration, StringComparison.Ordinal);
    }
}
