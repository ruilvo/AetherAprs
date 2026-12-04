// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Tests.Helpers;

using Microsoft.Extensions.Logging;

using Xunit;

namespace AetherAprs.Tests.Configuration;

/// <summary>
/// The Icom link hierarchy mirrors the KISS transport hierarchy exactly (ADR-0020):
/// a port type carrying a polymorphic link, persisted as an owned row and read back
/// defensively so a damaged link leaves an Icom port that can still be edited.
/// </summary>
public sealed class IcomLinkSettingsTests
{
    [Fact]
    public void ANetworkLink_RoundTripsThroughItsRecord()
    {
        IcomSettings original = new()
        {
            Link = new IcomNetworkLinkSettings { Host = "ic705.lan", Port = 50001 }
        };

        PortRecord record = PortRecordMapper.ToRecord(new PortConfig
        {
            Id = Guid.NewGuid(),
            Name = "IC-705",
            TypeSettings = original
        });

        Assert.Equal("icom", record.Type);
        Assert.NotNull(record.Icom);
        Assert.NotNull(record.Icom!.Network);
        Assert.Equal("ic705.lan", record.Icom.Network!.Host);
        Assert.Equal(50001, record.Icom.Network.Port);

        PortConfig restored = PortRecordMapper.ToConfig(record);
        IcomSettings icom = Assert.IsType<IcomSettings>(restored.TypeSettings);
        IcomNetworkLinkSettings link = Assert.IsType<IcomNetworkLinkSettings>(icom.Link);

        Assert.Equal("ic705.lan", link.Host);
        Assert.Equal(50001, link.Port);
    }

    [Fact]
    public void AMissingLinkRow_IsReportedUnusableButThePortStaysIcom()
    {
        // The operator edits an Icom port, not an untyped one. The KISS behaviour is
        // the precedent: a row with no usable transport keeps its settings object so
        // the editor can show what type of port it is and let the operator repair it.
        PortRecord record = new()
        {
            Id = Guid.NewGuid(),
            Name = "IC-705",
            Type = "icom"
        };
        RecordingLogger<IcomLinkSettingsTests> logger = new();

        PortConfig loaded = PortRecordMapper.ToConfig(record, logger);

        IcomSettings icom = Assert.IsType<IcomSettings>(loaded.TypeSettings);
        Assert.Null(icom.Link);

        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.Contains("Icom", StringComparison.Ordinal));
    }
}
