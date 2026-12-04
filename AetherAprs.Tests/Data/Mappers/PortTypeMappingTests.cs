// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Localization;
using AetherAprs.Tests.Helpers;

using Microsoft.Extensions.Logging;

using Xunit;

namespace AetherAprs.Tests.Data.Mappers;

public sealed class PortTypeMappingTests
{
    [Theory]
    [InlineData(PortType.AprsIs, 1)]
    [InlineData(PortType.Kiss, 2)]
    [InlineData(PortType.Afsk, 3)]
    [InlineData(PortType.Icom, 4)]
    public void EveryPortType_HasAnExplicitNumericValue(PortType type, int expected) =>
        Assert.Equal(expected, (int)type);

    [Fact]
    public void EveryPortType_RoundTripsThroughItsRecord()
    {
        foreach (PortType type in Enum.GetValues<PortType>())
        {
            PortConfig original = CreatePort(type);
            PortRecord record = PortRecordMapper.ToRecord(original);

            Assert.Equal(PortRecordMapper.ToStorageString(type), record.Type);
            Assert.True(PortRecordMapper.TryParsePortType(record.Type!, out PortType parsed));
            Assert.Equal(type, parsed);

            PortConfig restored = PortRecordMapper.ToConfig(record);
            IPortTypeSettings settings = Assert.IsAssignableFrom<IPortTypeSettings>(restored.TypeSettings);
            Assert.Equal(type, settings.Type);
        }
    }

    [Fact]
    public void EveryPortType_HasADisplayNameAndANameTemplate()
    {
        foreach (PortType type in Enum.GetValues<PortType>())
        {
            string name = PortTypeDisplayName.ForType(type);
            string template = PortTypeDisplayName.DefaultNameTemplate(type);

            Assert.False(string.IsNullOrWhiteSpace(name));
            Assert.NotEqual(Strings.Get("PortTypeUnknown"), name);
            Assert.False(string.IsNullOrWhiteSpace(template));

            if (type is not PortType.Kiss)
            {
                // The old catch-all named every new type "KISS Port n"; only a KISS
                // port may use that template now.
                Assert.NotEqual("DefaultKissPortName", template);
            }
        }
    }

    [Fact]
    public void Icom_HasADisplayNameAndANameTemplate()
    {
        string name = PortTypeDisplayName.ForType(PortType.Icom);
        string template = PortTypeDisplayName.DefaultNameTemplate(PortType.Icom);

        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.NotEqual(Strings.Get("PortTypeUnknown"), name);
        Assert.Equal("DefaultIcomPortName", template);
    }

    [Fact]
    public void AnUnknownStoredType_IsReportedNotIgnored()
    {
        PortRecord record = new() { Id = Guid.NewGuid(), Name = "Future", Type = "future-port" };
        RecordingLogger<PortTypeMappingTests> logger = new();

        PortConfig loaded = PortRecordMapper.ToConfig(record, logger);

        Assert.Null(loaded.TypeSettings);
        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.Contains("future-port", StringComparison.Ordinal));
    }

    private static PortConfig CreatePort(PortType type) => new()
    {
        Id = Guid.NewGuid(),
        Name = type.ToString(),
        TypeSettings = type switch
        {
            PortType.AprsIs => new AprsIsSettings(),
            PortType.Kiss => new KissSettings { Transport = new TcpKissTransportSettings() },
            PortType.Afsk => new SoundcardSettings(),
            PortType.Icom => new IcomSettings(),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown port type.")
        }
    };
}
