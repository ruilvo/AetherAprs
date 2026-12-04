// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Modems;
using AetherAprs.Modems.Icom;

using Xunit;

namespace AetherAprs.Tests.Modems.Icom;

/// <summary>
/// The descriptor table is how model variance is kept out of the control core
/// (ADR-0021). A row is data; an unresolved model is a refusal, never a guess.
/// </summary>
public sealed class ModelCatalogTests
{
    [Fact]
    public void TheIc705_IsPresentAndComplete()
    {
        IcomModelDescriptor descriptor = Assert.Single(IcomModelCatalog.All, entry =>
            string.Equals(entry.ModelId, "IC-705", StringComparison.Ordinal));

        Assert.Equal("IC-705", descriptor.ModelId);
        Assert.False(string.IsNullOrWhiteSpace(descriptor.DisplayName));
        Assert.NotEqual(0x00, descriptor.CivAddress);
        Assert.True(descriptor.MinimumFrequency.Value > 0.0);
        Assert.True(descriptor.MaximumFrequency.Value > descriptor.MinimumFrequency.Value);
        Assert.NotEmpty(descriptor.SupportedModes);
        Assert.True(descriptor.Audio.SampleRate.Value > 0);
        Assert.True(descriptor.Audio.Channels > 0);
        Assert.True(descriptor.Audio.BitsPerSample > 0);
        Assert.False(string.IsNullOrWhiteSpace(descriptor.ProtocolGeneration));
        Assert.True(descriptor.KeepAliveMissThreshold > 0);
    }

    [Fact]
    public void AnUnknownModel_FailsToResolveRatherThanGuessing()
    {
        Assert.False(IcomModelCatalog.TryFind("IC-9999", out IcomModelDescriptor? descriptor));
        Assert.Null(descriptor);
    }
}
