// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Configuration.Settings;
using AetherAprs.Models.Aprs;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Platform;
using AetherAprs.Tests.Helpers;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AetherAprs.Tests.Services.Configuration;

public sealed class ConfigurationServiceTests
{
    [Fact]
    public async Task SettingsRoundTripPersistsAprsSettings()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"Aprs\":{\"Callsign\":\"N0CALL\"}}");
            TestAppDataDirProvider provider = new(directory);
            ConfigurationService service = new(provider, NullLogger<ConfigurationService>.Instance);

            await service.UpdateAsync(settings => settings with
            {
                Aprs = settings.Aprs with
                {
                    Callsign = "CT7ALW",
                    SymbolTable = SymbolTable.Alternate,
                    SymbolCode = SymbolCode.GreaterThanSign,
                },
            }, TestContext.Current.CancellationToken);

#if DEBUG
            string savedPath = Path.Combine(directory, "appsettings.Development.json");
#else
            string savedPath = Path.Combine(directory, "appsettings.json");
#endif
            Assert.True(File.Exists(savedPath));
            Assert.Contains(
                "\"SymbolTableCharacter\"",
                File.ReadAllText(savedPath));
            ConfigurationService reloaded = new(provider, NullLogger<ConfigurationService>.Instance);
            Assert.Equal("CT7ALW", reloaded.Current.Aprs.Callsign);
            Assert.Equal(SymbolTable.Alternate, reloaded.Current.Aprs.SymbolTable);
            Assert.Equal(SymbolCode.GreaterThanSign, reloaded.Current.Aprs.SymbolCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ConstructorLoadsAprsSymbolDefaults()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"Aprs\":{\"Callsign\":\"N0CALL\"}}");
            ConfigurationService service = new(new TestAppDataDirProvider(directory), NullLogger<ConfigurationService>.Instance);

            Assert.Equal(SymbolTable.Primary, service.Current.Aprs.SymbolTable);
            Assert.Equal(SymbolCode.LeftSquareBracket, service.Current.Aprs.SymbolCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Constructor_ReportsEachInvalidValueAndBindsTheRemainder()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"Aprs\":{\"Callsign\":\"TOOLONGCALL\",\"Ssid\":99,"
                + "\"PacketRetentionDays\":45,\"BeaconComment\":\"kept\"}}");
            RecordingLogger<ConfigurationService> logger = new();
            ConfigurationService service = new(
                new TestAppDataDirProvider(directory),
                logger);

            // Both invalid values fall back to their defaults...
            Assert.Equal("N0CALL", service.Current.Aprs.Callsign);
            Assert.Equal(AprsSsid.PrimaryStation, service.Current.Aprs.Ssid);

            // ...without discarding the rest of the document.
            Assert.Equal(45, service.Current.Aprs.PacketRetentionDays);
            Assert.Equal("kept", service.Current.Aprs.BeaconComment);

            List<LogEntry> invalidWarnings = [.. logger.Entries
                .Where(entry => entry.Level == LogLevel.Warning
                    && entry.Message.Contains(
                        "Ignoring invalid settings value",
                        StringComparison.Ordinal))];
            Assert.Equal(2, invalidWarnings.Count);
            Assert.Contains(
                invalidWarnings,
                entry => entry.Message.Contains(
                    "Aprs:Callsign",
                    StringComparison.OrdinalIgnoreCase));
            Assert.Contains(
                invalidWarnings,
                entry => entry.Message.Contains(
                    "Aprs:Ssid",
                    StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Constructor_LoadsTemplatesAndFieldDefaultsFromAppSettings()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"SchemaVersion\":" + SettingsSchema.CurrentVersion + ",\"MessageTemplates\":{\"Templates\":["
                + "{\"Name\":\"APRS2SOTA Spot\",\"Destination\":\"SOTA\","
                + "\"Body\":\"{summit} {freq} {mode} {comment}\","
                + "\"FieldDefaults\":{\"summit\":\"W7A/XX-001\",\"freq\":\"144.300\","
                + "\"mode\":\"FM\",\"comment\":\"SOTA\"}}]}}");
            TestAppDataDirProvider provider = new(directory);
            ConfigurationService service = new(provider, NullLogger<ConfigurationService>.Instance);

            MessageTemplate template = Assert.Single(service.Current.MessageTemplates.Templates);
            Assert.Equal("APRS2SOTA Spot", template.Name);
            Assert.Equal("SOTA", template.Destination);
            Assert.Equal("{summit} {freq} {mode} {comment}", template.Body);
            Assert.Equal("144.300", template.FieldDefaults["freq"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Constructor_PreservesEmptyTemplatesFromAppSettings()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"SchemaVersion\":" + SettingsSchema.CurrentVersion + ",\"MessageTemplates\":{\"Templates\":[]}}");
            ConfigurationService service = new(new TestAppDataDirProvider(directory), NullLogger<ConfigurationService>.Instance);

            Assert.Empty(service.Current.MessageTemplates.Templates);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Constructor_SanitizesInvalidTemplates()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"SchemaVersion\":" + SettingsSchema.CurrentVersion + ",\"MessageTemplates\":{\"Templates\":["
                + "{\"Name\":\"Summit\",\"Destination\":\"SOTA\",\"Body\":\"{summit} on {freq}\"},"
                + "{\"Name\":\"Invalid\",\"Destination\":\"not valid!!\",\"Body\":\"x\"},"
                + "{\"Name\":\"summit\",\"Destination\":\"N0CALL-1\",\"Body\":\"y\"}]}}");
            ConfigurationService service = new(new TestAppDataDirProvider(directory), NullLogger<ConfigurationService>.Instance);

            MessageTemplate template = Assert.Single(service.Current.MessageTemplates.Templates);
            Assert.Equal("Summit", template.Name);
            Assert.Equal("SOTA", template.Destination);
            Assert.Equal("{summit} on {freq}", template.Body);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ThemeRoundTripPersistsThemeMode()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"Aprs\":{\"Callsign\":\"N0CALL\"}}");
            TestAppDataDirProvider provider = new(directory);
            ConfigurationService service = new(provider, NullLogger<ConfigurationService>.Instance);

            // Default is System (follow OS).
            Assert.Equal(ThemeMode.System, service.Current.Theme);

            await service.UpdateAsync(settings => settings with { Theme = ThemeMode.Dark }, TestContext.Current.CancellationToken);

            ConfigurationService reloaded = new(provider, NullLogger<ConfigurationService>.Instance);
            Assert.Equal(ThemeMode.Dark, reloaded.Current.Theme);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Snapshot_IsImmutableSoCallersCannotMutateLiveSettings()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"SchemaVersion\":" + SettingsSchema.CurrentVersion + ",\"MessageTemplates\":{\"Templates\":["
                + "{\"Name\":\"Spot\",\"Destination\":\"SOTA\",\"Body\":\"hello\"}]}}");
            ConfigurationService service = new(new TestAppDataDirProvider(directory), NullLogger<ConfigurationService>.Instance);

            AppSettings snapshot = service.Current;
            MessageTemplate template = Assert.Single(snapshot.MessageTemplates.Templates);
            Assert.Equal("Spot", template.Name);

            // A replacement built from the snapshot is a new value; the live
            // snapshot the service published is untouched.
            _ = snapshot with
            {
                MessageTemplates = snapshot.MessageTemplates with
                {
                    Templates =
                    [
                        .. snapshot.MessageTemplates.Templates,
                        new MessageTemplate { Name = "Extra", Destination = "N0CALL", Body = "extra" },
                    ],
                },
            };

            MessageTemplate live = Assert.Single(service.Current.MessageTemplates.Templates);
            Assert.Equal("Spot", live.Name);
            Assert.Equal("SOTA", live.Destination);
            Assert.Equal("hello", live.Body);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task UpdateAsync_SerializesConcurrentPartialUpdates()
    {
        using ConfigurationFixture fixture = new();
        TaskCompletionSource firstEntered = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Task<AppSettings> first = Task.Run(() => fixture.Service.UpdateAsync(settings =>
        {
            firstEntered.SetResult();
            releaseFirst.Task.WaitAsync(TestTimeouts.TestTimeout, cancellationToken)
                .GetAwaiter().GetResult();

            return settings with { Aprs = settings.Aprs with { Callsign = "FIRST" } };
        }, cancellationToken), cancellationToken);

        Task second = Task.CompletedTask;
        try
        {
            await firstEntered.Task.WaitAsync(TestTimeouts.TestTimeout, cancellationToken);
            second = fixture.Service.UpdateAsync(
                settings => settings with { Theme = ThemeMode.Dark },
                cancellationToken);
            Assert.False(second.IsCompleted);
            Assert.Equal("N0CALL", fixture.Service.Current.Aprs.Callsign);
        }
        finally
        {
            releaseFirst.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TestTimeouts.TestTimeout, cancellationToken);
        }

        using ConfigurationService reloaded = fixture.Reload();
        Assert.Equal("FIRST", reloaded.Current.Aprs.Callsign);
        Assert.Equal(ThemeMode.Dark, reloaded.Current.Theme);
    }

    [Fact]
    public async Task UpdateAsync_WhenTransformThrows_LeavesCommittedSettingsUnchanged()
    {
        using ConfigurationFixture fixture = new();
        int changes = 0;
        fixture.Service.SettingsChanged += (_, _) => changes++;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.UpdateAsync(settings => throw new InvalidOperationException("Patch failed."), TestContext.Current.CancellationToken).WaitAsync(TestTimeouts.TestTimeout, TestContext.Current.CancellationToken));

        using ConfigurationService reloaded = fixture.Reload();
        Assert.Equal(ThemeMode.System, fixture.Service.Current.Theme);
        Assert.Equal(ThemeMode.System, reloaded.Current.Theme);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Constructor_RejectsAnOverLongBeaconCommentFromTheFile()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"Aprs\":{\"Callsign\":\"N0CALL\",\"BeaconComment\":\"" + new string('x', 44) + "\"}}");
            ConfigurationService service = new(
                new TestAppDataDirProvider(directory),
                NullLogger<ConfigurationService>.Instance);

            // The same limit the page enforces, applied to a hand-edited file: the
            // bad value is skipped and the shipped default takes over.
            Assert.Equal(new AprsSettings().BeaconComment, service.Current.Aprs.BeaconComment);
            Assert.True(service.Current.Aprs.BeaconComment!.Length <= SettingsValidation.MaxBeaconCommentLength);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Constructor_RejectsAnInvalidDigipeaterPathFromTheFile()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"Aprs\":{\"Callsign\":\"N0CALL\",\"DigipeaterPath\":\"NOT A HOP\"}}");
            ConfigurationService service = new(
                new TestAppDataDirProvider(directory),
                NullLogger<ConfigurationService>.Instance);

            // A path the AX.25 encoder would throw on never reaches the snapshot.
            Assert.Equal(new AprsSettings().DigipeaterPath, service.Current.Aprs.DigipeaterPath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

#if DEBUG
    [Fact]
    public void DevelopmentFile_OverridesTheBaseFileOnRead()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"Aprs\":{\"Callsign\":\"N0CALL\",\"BeaconComment\":\"base\"}}");
            File.WriteAllText(
                Path.Combine(directory, "appsettings.Development.json"),
                "{\"Aprs\":{\"BeaconComment\":\"development\"}}");

            ConfigurationService service = new(
                new TestAppDataDirProvider(directory),
                NullLogger<ConfigurationService>.Instance);

            // The development file only declares the values it wants to override.
            Assert.Equal("N0CALL", service.Current.Aprs.Callsign);
            Assert.Equal("development", service.Current.Aprs.BeaconComment);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveInDebugBuild_WritesBothSettingsFilesInSync()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "appsettings.json"),
                "{\"Aprs\":{\"Callsign\":\"N0CALL\"},\"Logging\":{\"Base\":\"base\"}}");
            File.WriteAllText(
                Path.Combine(directory, "appsettings.Development.json"),
                "{\"Logging\":{\"Debug\":\"development\"}}");
            TestAppDataDirProvider provider = new(directory);
            ConfigurationService service = new(provider, NullLogger<ConfigurationService>.Instance);

            await service.UpdateAsync(
                settings => settings with { Aprs = settings.Aprs with { Callsign = "CT7ALW" } },
                TestContext.Current.CancellationToken);

            string basePath = Path.Combine(directory, "appsettings.json");
            string developmentPath = Path.Combine(directory, "appsettings.Development.json");

            // Both files hold the same snapshot, so the layered read cannot resurrect
            // a value the operator changed.
            Assert.Contains("\"Callsign\": \"CT7ALW\"", File.ReadAllText(basePath));
            Assert.Contains("\"Callsign\": \"CT7ALW\"", File.ReadAllText(developmentPath));

            // Each file keeps its own logging section, which is why the development
            // file exists in a debug build.
            Assert.Contains("\"Base\": \"base\"", File.ReadAllText(basePath));
            Assert.Contains("\"Debug\": \"development\"", File.ReadAllText(developmentPath));

            ConfigurationService reloaded = new(provider, NullLogger<ConfigurationService>.Instance);
            Assert.Equal("CT7ALW", reloaded.Current.Aprs.Callsign);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CorruptDevelopmentFile_IsQuarantinedWithoutTouchingTheBaseFile()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string basePath = Path.Combine(directory, "appsettings.json");
            File.WriteAllText(basePath, "{\"Aprs\":{\"Callsign\":\"CT7ALW\"}}");
            File.WriteAllText(
                Path.Combine(directory, "appsettings.Development.json"),
                "{ not json ");

            ConfigurationService service = new(
                new TestAppDataDirProvider(directory),
                NullLogger<ConfigurationService>.Instance);

            Assert.Equal("CT7ALW", service.Current.Aprs.Callsign);
            Assert.True(File.Exists(basePath));
            Assert.Empty(Directory.GetFiles(directory, "appsettings.json.corrupt-*"));
            Assert.NotEmpty(Directory.GetFiles(directory, "appsettings.Development.json.corrupt-*"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
#endif

    private sealed class ConfigurationFixture : IDisposable
    {
        private readonly string _directory = CreateTemporaryDirectory();

        public ConfigurationFixture()
        {
            File.WriteAllText(
                Path.Combine(_directory, "appsettings.json"),
                "{\"Aprs\":{\"Callsign\":\"N0CALL\"}}");
            Service = Reload();
        }

        public ConfigurationService Service { get; }

        public ConfigurationService Reload() =>
            new(new TestAppDataDirProvider(_directory), NullLogger<ConfigurationService>.Instance);

        public void Dispose()
        {
            Service.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"AetherAprsTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class TestAppDataDirProvider(string directory) : IAppDataDirProviderService
    {
        public string GetAppDataDirectory() => directory;

        public string GetPrivateAppDataDirectory() => directory;
    }
}
