// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// The collection every headless UI test belongs to, marked so the runner never starts
/// one of them beside another collection.
/// </summary>
/// <remarks>
/// Avalonia allows a single <see cref="Avalonia.Application"/> per process, and the
/// headless session that owns it is shared by the whole assembly. Two UI tests running
/// at once would therefore drive the same dispatcher and the same global registries
/// (<c>DialogHost</c> identifiers are registered by name, and the theme variant lives on
/// the application), so the outcome would depend on scheduling instead of on the code.
/// Serializing this collection is what makes an assertion mean something; only the UI
/// tests pay for it, and the rest of the suite still runs in parallel.
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeadlessUiCollection
{
    /// <summary>The collection name the headless tests declare.</summary>
    public const string Name = "Headless UI";
}
