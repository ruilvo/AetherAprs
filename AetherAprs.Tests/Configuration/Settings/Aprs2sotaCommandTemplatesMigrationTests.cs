// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

using AetherAprs.Configuration.Settings;
using AetherAprs.Configuration.Settings.Documents;
using AetherAprs.Configuration.Settings.Migrations;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Messaging;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Configuration.Settings;

public sealed class Aprs2sotaCommandTemplatesMigrationTests
{
    private static readonly Aprs2sotaCommandTemplatesMigration Migration = new();

    [Fact]
    public void Apply_AppendsEveryCommandTemplateAfterTheTemplatesTheDocumentAlreadyHas()
    {
        Dictionary<string, string?> values = WithTheSpotTemplate();

        Migration.Apply(values, NullLogger.Instance);

        MessageTemplatesSettings templates = Bind(values);
        Assert.Equal("APRS2SOTA Spot", templates.Templates[0].Name);
        Assert.Equal(
            [
                "APRS2SOTA Help",
                "APRS2SOTA Last Spots",
                "APRS2SOTA My Last Spots",
                "APRS2SOTA Time",
                "APRS2SOTA Spots",
                "APRS2SOTA Alerts",
            ],
            templates.Templates.Skip(1).Select(template => template.Name));
        Assert.All(
            templates.Templates.Skip(1),
            template => Assert.Equal("APRS2SOTA", template.Destination));
    }

    [Fact]
    public void Apply_RunTwice_AddsNothingTheSecondTime()
    {
        Dictionary<string, string?> values = WithTheSpotTemplate();
        Migration.Apply(values, NullLogger.Instance);
        Dictionary<string, string?> afterFirstRun = new(values);

        Migration.Apply(values, NullLogger.Instance);

        Assert.Equal(afterFirstRun, values);
        Assert.Equal(7, Bind(values).Templates.Count);
    }

    [Fact]
    public void Apply_OnADocumentWithoutTemplates_StartsTheListAtTheFirstPosition()
    {
        Dictionary<string, string?> values = [];

        Migration.Apply(values, NullLogger.Instance);

        Assert.True(values.ContainsKey("MessageTemplates:Templates:0:Name"));
        Assert.Equal(6, Bind(values).Templates.Count);
    }

    [Fact]
    public void Apply_WhenTheOperatorAlreadyHasATemplateWithTheSameName_KeepsTheirs()
    {
        Dictionary<string, string?> values = new()
        {
            ["MessageTemplates:Templates:0:Name"] = "APRS2SOTA Help",
            ["MessageTemplates:Templates:0:Destination"] = "APRS2SOTA",
            ["MessageTemplates:Templates:0:Body"] = "?",
        };

        Migration.Apply(values, NullLogger.Instance);

        MessageTemplatesSettings templates = Bind(values);
        MessageTemplate help = Assert.Single(templates.Templates, template => template.Name == "APRS2SOTA Help");
        Assert.Equal("?", help.Body);
        Assert.Equal(6, templates.Templates.Count);
    }

    [Fact]
    public void Apply_LeavesEveryAppendedTemplateUsableWithItsOwnDefaults()
    {
        Dictionary<string, string?> values = [];
        Migration.Apply(values, NullLogger.Instance);
        MessageTemplateService service = new(Substitute.For<IConfigurationService>());

        foreach (MessageTemplate template in Bind(values).Templates)
        {
            string? message = service.Apply(
                template,
                new Dictionary<string, string>(template.FieldDefaults));

            Assert.NotNull(message);
            Assert.StartsWith("/", message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Apply_DefaultParameters_CarryTheirOwnSlashSoAnEmptyOneDropsOut()
    {
        Dictionary<string, string?> values = [];
        Migration.Apply(values, NullLogger.Instance);
        MessageTemplateService service = new(Substitute.For<IConfigurationService>());
        MessageTemplate spots = Assert.Single(
            Bind(values).Templates,
            template => template.Name == "APRS2SOTA Spots");

        string? withDefaults = service.Apply(spots, new Dictionary<string, string>(spots.FieldDefaults));
        string? withFilters = service.Apply(spots, new Dictionary<string, string>(spots.FieldDefaults)
        {
            ["full"] = "/full",
            ["band"] = "/10m",
        });

        Assert.Equal("/spots/3", withDefaults);
        Assert.Equal("/spots/3/full/10m", withFilters);
    }

    private static Dictionary<string, string?> WithTheSpotTemplate() => new()
    {
        ["MessageTemplates:Templates:0:Name"] = "APRS2SOTA Spot",
        ["MessageTemplates:Templates:0:Destination"] = "SOTA",
        ["MessageTemplates:Templates:0:Body"] = "{summit} {freq} {mode} {comment}",
        ["MessageTemplates:Templates:0:FieldDefaults:comment"] = "SOTA",
    };

    private static MessageTemplatesSettings Bind(Dictionary<string, string?> values)
    {
        AppSettingsDocument document = new();
        new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build()
            .Bind(document);
        return document.ToSettings().MessageTemplates;
    }
}
