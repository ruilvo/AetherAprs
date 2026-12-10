// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;

using AetherAprs.Services.Platform;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// A throwaway application-data directory with the settings files the production
/// build ships, so a boot test loads the same configuration a device does.
/// </summary>
/// <remarks>
/// The provider is a real <see cref="IAppDataDirProviderService"/>: the container and
/// the settings adapter read the directories through the same contract the Android
/// head implements, so the test does not need a substitute that could disagree with
/// the shipped behaviour.
/// </remarks>
internal sealed class HeadlessBootData : IAppDataDirProviderService, IDisposable
{
    private const int DeleteAttempts = 80;
    private static readonly TimeSpan DeleteRetryDelay = TimeSpan.FromMilliseconds(25);

    private readonly bool _ownsDirectory;

    private HeadlessBootData(string directory, bool ownsDirectory)
    {
        Directory = directory;
        _ownsDirectory = ownsDirectory;
    }

    /// <summary>Gets the directory that holds the settings file and the database.</summary>
    public string Directory { get; }

    /// <summary>
    /// Returns boot data that reuses an existing directory. The returned instance does
    /// not own the directory and <see cref="Dispose"/> will not delete it.
    /// </summary>
    public static HeadlessBootData Reuse(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return new HeadlessBootData(directory, ownsDirectory: false);
    }

    /// <summary>
    /// Creates a data directory seeded with the settings files the Android head
    /// extracts from its APK assets.
    /// </summary>
    /// <param name="settingsJson">The base settings document to write.</param>
    public static HeadlessBootData Create(string settingsJson)
    {
        ArgumentNullException.ThrowIfNull(settingsJson);

        string directory = Path.Combine(Path.GetTempPath(), $"AetherAprsBoot-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "appsettings.json"), settingsJson);

        return new HeadlessBootData(directory, ownsDirectory: true);
    }

    /// <summary>
    /// Creates a data directory that declares a schema version newer than this build,
    /// which is the state an operator reaches by installing an older APK over a newer one.
    /// </summary>
    public static HeadlessBootData CreateWithNewerSettingsSchema(int schemaVersion)
    {
        string json = $$"""
            {
              "{{AetherAprs.Configuration.Settings.SettingsSchema.VersionPropertyName}}": {{schemaVersion}},
              "Logging": {
                "LogLevel": {
                  "Default": "Information"
                }
              }
            }
            """;

        return Create(json);
    }

    /// <inheritdoc />
    public string GetAppDataDirectory() => Directory;

    /// <inheritdoc />
    public string GetPrivateAppDataDirectory() => Directory;

    /// <summary>Lists the files that exist in the data directory.</summary>
    public IReadOnlyList<string> GetFileNames()
    {
        List<string> names = [.. System.IO.Directory.GetFiles(Directory)];
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    public void Dispose()
    {
        if (_ownsDirectory)
        {
            DeleteDirectory(Directory);
        }
    }

    private static void DeleteDirectory(string directory)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        if (!System.IO.Directory.Exists(directory))
        {
            return;
        }

        for (int attempt = 1; attempt <= DeleteAttempts; attempt++)
        {
            try
            {
                System.IO.Directory.Delete(directory, recursive: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == DeleteAttempts)
                {
                    return;
                }

                System.Threading.Tasks.Task.Delay(DeleteRetryDelay).GetAwaiter().GetResult();
            }
        }
    }
}
