// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Configuration.Settings.Migrations;

/// <summary>
/// Adds the APRS2SOTA command templates to documents that were written before
/// the commands were shipped as defaults.
/// </summary>
/// <remarks>
/// <para>
/// The parameter placeholders carry their own separator (for example
/// <c>/spots{number}{full}</c> with <c>{number}</c> defaulting to <c>/3</c>), so an
/// optional parameter that the operator leaves empty drops out of the message
/// instead of leaving a dangling slash for the bot to reject.
/// </para>
/// <para>
/// The migration is idempotent: a template whose name is already present is left
/// exactly as the operator has it, so a renamed or edited copy survives and a
/// second run changes nothing.
/// </para>
/// </remarks>
public sealed class Aprs2sotaCommandTemplatesMigration : ISettingsMigration
{
    private const string TemplatesSection = "MessageTemplates:Templates";

    private const string NameKeySuffix = ":Name";

    /// <summary>
    /// Templates this migration adds, in the order they are appended.
    /// </summary>
    private static readonly MessageTemplate[] AddedTemplates =
    [
        Create("APRS2SOTA Help", "/help"),
        Create("APRS2SOTA Last Spots", "/last{number}{full}", ("number", "/3")),
        Create("APRS2SOTA My Last Spots", "/mylast{number}{full}", ("number", "/3")),
        Create("APRS2SOTA Time", "/time{zone}"),
        Create(
            "APRS2SOTA Spots",
            "/spots{number}{ref}{full}{band}{mode}{name}{by}",
            ("number", "/3")),
        Create(
            "APRS2SOTA Alerts",
            "/alerts{number}{ref}{full}{name}{by}",
            ("number", "/3")),
    ];

    /// <inheritdoc />
    public int FromVersion => 1;

    /// <inheritdoc />
    public void Apply(IDictionary<string, string?> values, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(logger);

        HashSet<string> existingNames = ReadTemplateNames(values);
        int nextIndex = FindNextIndex(values);
        foreach (MessageTemplate template in AddedTemplates)
        {
            if (!existingNames.Add(template.Name))
            {
                continue;
            }

            WriteTemplate(values, nextIndex, template);
            nextIndex++;
            logger.LogInformation(
                "Added the default message template {TemplateName}.",
                template.Name);
        }
    }

    private static MessageTemplate Create(string name, string body, params (string Name, string Value)[] defaults)
    {
        Dictionary<string, string> fieldDefaults = [with(defaults.Length)];
        foreach ((string fieldName, string value) in defaults)
        {
            fieldDefaults[fieldName] = value;
        }

        return new MessageTemplate
        {
            Name = name,
            Destination = "APRS2SOTA",
            Body = body,
            FieldDefaults = fieldDefaults,
        };
    }

    /// <summary>Collects the names of the templates the document already holds.</summary>
    /// <param name="values">Flattened settings key/value pairs.</param>
    private static HashSet<string> ReadTemplateNames(IDictionary<string, string?> values)
    {
        HashSet<string> names = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (KeyValuePair<string, string?> pair in values)
        {
            if (!IsTemplateProperty(pair.Key, NameKeySuffix))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(pair.Value))
            {
                names.Add(pair.Value.Trim());
            }
        }

        return names;
    }

    /// <summary>
    /// Finds the first list position after the templates the document already has.
    /// </summary>
    /// <param name="values">Flattened settings key/value pairs.</param>
    /// <remarks>
    /// The index, not the item count, decides where the list ends: a document that
    /// lost a row still keeps the positions of the rows after it.
    /// </remarks>
    private static int FindNextIndex(IDictionary<string, string?> values)
    {
        int next = 0;
        foreach (KeyValuePair<string, string?> pair in values)
        {
            if (!TryReadIndex(pair.Key, out int index))
            {
                continue;
            }

            next = Math.Max(next, index + 1);
        }

        return next;
    }

    private static void WriteTemplate(IDictionary<string, string?> values, int index, MessageTemplate template)
    {
        string root = string.Concat(
            TemplatesSection,
            ":",
            index.ToString(CultureInfo.InvariantCulture));
        values[string.Concat(root, ":Name")] = template.Name;
        values[string.Concat(root, ":Destination")] = template.Destination;
        values[string.Concat(root, ":Body")] = template.Body;
        foreach (KeyValuePair<string, string> pair in template.FieldDefaults)
        {
            values[string.Concat(root, ":FieldDefaults:", pair.Key)] = pair.Value;
        }
    }

    private static bool IsTemplateProperty(string key, string suffix) =>
        key.StartsWith(TemplatesSection + ":", StringComparison.OrdinalIgnoreCase)
            && key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    private static bool TryReadIndex(string key, out int index)
    {
        index = 0;
        if (!key.StartsWith(TemplatesSection + ":", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int start = TemplatesSection.Length + 1;
        int end = key.IndexOf(':', start);
        if (end < 0)
        {
            return false;
        }

        return int.TryParse(
            key.AsSpan(start, end - start),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out index);
    }
}
