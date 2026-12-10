// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AetherAprs.Tests.Architecture;

/// <summary>
/// Enforces the persistence, resource ownership, and presentation boundaries
/// described in the architecture roadmap (work items R0.2 through R3).
/// </summary>
/// <remarks>
/// The scan runs over the production source tree rather than compiled metadata so
/// it reports the exact symbol that broke a rule. Comments and string literal
/// contents are stripped first: code is the only thing that creates a dependency.
/// </remarks>
internal static class ArchitectureBoundaryScanner
{
    /// <summary>
    /// Files permitted to open a database context or mutate persisted state. These
    /// are the data infrastructure and the composition root, not feature services.
    /// </summary>
    private static readonly HashSet<string> PersistenceOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Data/AppDbContext.cs",
        "AetherAprs/Data/AppDbContextFactory.cs",
        "AetherAprs/Data/AppSavedDataInitializer.cs",
        "AetherAprs/Data/SqliteRuntimeRegistration.cs",
        "AetherAprs/Data/SqliteRuntimeReader.cs",
        "AetherAprs/Data/SqliteRuntimeWriter.cs",
        "AetherAprs/Data/Packets/PacketQueryService.cs",
        "AetherAprs/Data/Packets/PacketStorageService.cs",
        "AetherAprs/Data/Maintenance/LocalDataMaintenanceService.cs",
        "AetherAprs/Data/Ports/PortRegistry.cs",
        "AetherAprs/Data/Ports/SessionStateStore.cs",
        "AetherAprs/Data/Messaging/OutboxMessageStore.cs",
        "AetherAprs/Data/Beaconing/BeaconStateStore.cs",
        "AetherAprs/Data/Transmission/BeaconOutboxStore.cs",
        "AetherAprs/Data/MapTiles/DatabaseTileCache.cs",
        "AetherAprs/Factories/ServiceProviderFactory.cs",
        "AetherAprs/DesignData.cs"
    ];

    /// <summary>
    /// Files permitted to marshal work onto the Avalonia UI thread. These are the
    /// presentation adapters for that concern.
    /// </summary>
    private static readonly HashSet<string> UiThreadOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Services/UI/AvaloniaUiDispatcher.cs",
        "AetherAprs/Services/UI/SnackbarTransientFeedbackService.cs",
        "AetherAprs/Behaviors/ScrollToFocusedControlBehavior.cs"
    ];

    /// <summary>
    /// Files permitted to construct a modem. Transport selection belongs to the
    /// modem factory, so no session or feature code may pick a transport itself.
    /// </summary>
    private static readonly HashSet<string> ModemConstructionOwners =
    [
with(StringComparer.Ordinal),         "AetherAprs/Services/Ports/ModemFactory.cs"
    ];

    /// <summary>
    /// Files permitted to name a port modem. Sessions are owned by the session
    /// manager, so no caller can hold, start, stop, or dispose a modem instance.
    /// </summary>
    private static readonly HashSet<string> ModemAccessOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Services/Ports/IModemFactory.cs",
        "AetherAprs/Services/Ports/ModemFactory.cs",
        "AetherAprs/Services/Ports/PortSessionManager.cs"
    ];

    /// <summary>
    /// Files permitted to create a bounded work queue. A queue is a resource with a
    /// consumer and a drop policy, so it needs a named owner rather than being
    /// created wherever a burst happens to arrive.
    /// </summary>
    private static readonly HashSet<string> BoundedQueueOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Services/Bluetooth/BluetoothAdvertisementBuffer.cs",
        "AetherAprs/Services/Concurrency/SerializedWorkQueue.cs",
        "AetherAprs/Data/SqliteRuntimeWriter.cs",
        "AetherAprs/Services/Packets/PacketIngestPipeline.cs",
        "AetherAprs/Services/Ports/DigipeatRouter.cs",
        "AetherAprs/Services/Ports/SessionStateWriter.cs",
        "AetherAprs/Services/Ports/SessionTelemetryIntake.cs",
        "AetherAprs/Modems/SampleRing.cs",
        "AetherAprs.Android/Services/Transports/BluetoothLeGattDuplexStream.cs"
    ];

    /// <summary>
    /// Files permitted to name the platform foreground service. Keep-alive state
    /// is serialized by the keep-alive service, so feature code holds a reason
    /// instead of starting or stopping the platform service itself.
    /// </summary>
    private static readonly HashSet<string> ForegroundServiceOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Services/Platform/IForegroundService.cs",
        "AetherAprs/Services/Platform/NoOpForegroundService.cs",
        "AetherAprs/Services/Platform/KeepAliveService.cs",
        "AetherAprs.Android/Services/Platform/AndroidForegroundService.cs",
        "AetherAprs.Android/Application.cs",
        "AetherAprs/Factories/ServiceProviderFactory.cs",
        "AetherAprs/DesignData.cs"
    ];

    /// <summary>
    /// Files permitted to name a settings document. Binding documents exist only so
    /// the configuration provider can assign values key by key; every other caller
    /// reads the immutable snapshot instead.
    /// </summary>
    private static readonly HashSet<string> SettingsDocumentOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Configuration/Settings/Documents/AppSettingsDocument.cs",
        "AetherAprs/Configuration/Settings/Documents/AprsSettingsDocument.cs",
        "AetherAprs/Configuration/Settings/Documents/MapSettingsDocument.cs",
        "AetherAprs/Configuration/Settings/Documents/MessageTemplatesSettingsDocument.cs",
        "AetherAprs/Configuration/Settings/Documents/MessageTemplateDocument.cs",
        "AetherAprs/Services/Configuration/ConfigurationService.cs"
    ];

    /// <summary>
    /// Files permitted to declare a startup step. The sequence is a composition-root
    /// concern: a feature that needs work at startup asks the factory for a step, so
    /// the order stays in one reviewable place.
    /// </summary>
    private static readonly HashSet<string> StartupSequenceOwners =
    [
with(StringComparer.Ordinal),         "AetherAprs/Factories/StartupStepFactory.cs"
    ];

    /// <summary>
    /// Files permitted to build a service provider. Only the composition root owns
    /// containers; a second container would hide registrations from validation.
    /// </summary>
    private static readonly HashSet<string> ContainerOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Factories/ServiceProviderFactory.cs",
        "AetherAprs/DesignData.cs"
    ];

    /// <summary>
    /// Files permitted to write to logcat directly. Android entry points log
    /// through <c>ILogger</c>; the logcat provider is the single adapter that
    /// translates those records for the platform before the container exists.
    /// </summary>
    private static readonly HashSet<string> AndroidLogcatOwners =
    [
with(StringComparer.Ordinal),         "AetherAprs.Android/Services/Platform/AndroidLogcatLoggerProvider.cs"
    ];

    /// <summary>
    /// Files permitted to hold a string-keyed dictionary (A021). Each entry is a
    /// serialization edge, a settings binding document, or an in-memory index that
    /// never leaves its owner; the Phase 8 typing tasks convert or delete them.
    /// </summary>
    private static readonly HashSet<string> StringKeyedDictionaryOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/DesignData.cs", // design-time sample data, never runtime state
        "AetherAprs/Configuration/Settings/MessageTemplate.cs", // template defaults, serialized
        "AetherAprs/Configuration/Settings/Documents/MessageTemplateDocument.cs", // settings binding document (A009)
        "AetherAprs/Data/Packets/PacketQueryService.cs", // T-092
        "AetherAprs/Modems/Afsk/TxTiming.cs", // duplicate-suppression table, private to the type
        "AetherAprs/Services/Configuration/ConfigurationService.cs", // T-099
        "AetherAprs/Configuration/Settings/Migrations/Aprs2sotaCommandTemplatesMigration.cs", // settings migration edge
        "AetherAprs/Configuration/Settings/Migrations/LegacySymbolKeyNormalizer.cs", // settings migration edge (T-099)
        "AetherAprs/Configuration/Settings/Migrations/SettingsMigrationPipeline.cs", // settings migration edge (T-099)
        "AetherAprs/Configuration/Settings/Migrations/UnversionedSettingsMigration.cs", // settings migration edge (T-099)
        "AetherAprs/Services/Messaging/IMessageTemplateService.cs", // T-095
        "AetherAprs/Services/Messaging/MessageService.cs", // T-103
        "AetherAprs/Services/Messaging/MessageTemplateService.cs", // T-095
        "AetherAprs/Services/Packets/IPacketQueryService.cs", // T-092
        "AetherAprs/Services/UI/MbTilesTileSource.cs", // tile-scheme lookup
        "AetherAprs/Services/UI/ReceivedBeaconsMapLayerService.cs", // T-106
        "AetherAprs/ViewModels/ViewModelBase.cs", // per-property validation errors
        "AetherAprs/ViewModels/Components/MessageTemplateDialogViewModel.cs", // T-114
    ];

    /// <summary>
    /// Files permitted to dispatch on a runtime type (A022). The composition root,
    /// the settings JSON context, the storage mappers and the connector registries
    /// are the only places where a <see cref="Type"/> is an identity; everywhere else
    /// the code switches on a closed enum.
    /// </summary>
    private static readonly HashSet<string> RuntimeTypeDispatchOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Behaviors/KeyboardInsetsBehavior.cs", // platform inset type lookup (T-109)
        "AetherAprs/Configuration/Settings/SettingsJsonContext.cs", // JSON context
        "AetherAprs/Data/SqliteRuntimeReader.cs", // stored-payload dispatch (T-087, T-088)
        "AetherAprs/Factories/CoreServiceOverrides.cs", // composition root
        "AetherAprs/Localization/Strings.cs", // resource manager lookup
        "AetherAprs/Models/Aprs/AprsSsid.cs", // type-converter attribute
        "AetherAprs/Models/Aprs/SymbolCode.cs", // type-converter attribute
        "AetherAprs/Models/Aprs/SymbolTable.cs", // type-converter attribute
        "AetherAprs/Services/UI/NavigationService.cs", // view-model to page map (T-115)
        "AetherAprs/Transports/Kiss/KissConnectionProgress.cs", // transport-kind mapper
        "AetherAprs/Transports/Kiss/TcpKissStreamConnector.cs", // connector registry
        "AetherAprs/Transports/Kiss/UnsupportedBluetoothClassicKissStreamConnector.cs", // connector registry
        "AetherAprs/Transports/Kiss/UnsupportedBluetoothLeKissStreamConnector.cs", // connector registry
        "AetherAprs/ViewModels/RootTabs.cs", // tab registry
        "AetherAprs.Android/MainActivity.cs", // platform component wiring (T-108)
        "AetherAprs.Android/Services/Platform/AndroidForegroundService.cs", // platform component wiring (T-108)
        "AetherAprs.Android/Services/Platform/AndroidNotificationService.cs", // platform service lookup (T-108)
        "AetherAprs.Android/Services/Platform/ApplicationLog.cs", // platform type-name logging
        "AetherAprs.Android/Services/Transports/BluetoothClassicKissStreamConnector.cs", // connector registry
        "AetherAprs.Android/Services/Transports/BluetoothLeKissStreamConnector.cs", // connector registry
    ];

    /// <summary>
    /// Named resilience owners (A023): a boundary that must survive one failing block
    /// before it stops the worker catches <c>Exception</c> here. A new file must not
    /// join this list; Phase 8 moves each subsystem onto a domain result (T-095 to
    /// T-108, T-116 to T-119) and deletes the entry with the change.
    /// </summary>
    private static readonly HashSet<string> ExceptionBoundaryOwners =
    [
        with(StringComparer.Ordinal),
        // Application entry points.
        "AetherAprs/App.axaml.cs",
        "AetherAprs/Services/Startup/ApplicationStartup.cs",
        "AetherAprs/Services/Startup/StartupLifecycle.cs",
        // Persistence adapters (T-097, T-116, T-087).
        "AetherAprs/Data/AppSavedDataInitializer.cs",
        "AetherAprs/Factories/ServiceProviderFactory.cs", // corrupt-JSON tolerance feeds quarantine (ADR-0037)
        "AetherAprs/Data/Maintenance/LocalDataMaintenanceService.cs",
        "AetherAprs/Data/Mappers/PacketRecordMapper.cs",
        "AetherAprs/Data/MapTiles/DatabaseTileCache.cs",
        "AetherAprs/Data/Messaging/OutboxMessageStore.cs",
        "AetherAprs/Data/Packets/PacketQueryService.cs",
        "AetherAprs/Data/Packets/PacketStorageService.cs",
        "AetherAprs/Data/SqliteRuntimeWriter.cs",
        "AetherAprs/Configuration/Settings/Migrations/LegacySymbolKeyNormalizer.cs", // settings legacy repair (T-099)
        // Modems and transports: one bad block must not stop the port.
        "AetherAprs/Modems/Afsk/AfskModem.cs",
        "AetherAprs/Modems/Aprs/AprsInfoFieldParser.cs",
        "AetherAprs/Modems/Aprs/AprsInfoFieldSerializer.cs",
        "AetherAprs/Modems/Aprs/AprsIsModem.cs",
        "AetherAprs/Modems/Aprs/AprsRfModem.cs",
        "AetherAprs/Modems/Kiss/KissModem.cs",
        "AetherAprs/Transports/Kiss/TcpKissStreamConnector.cs",
        // Services and lifecycle.
        "AetherAprs/Services/Beaconing/BeaconService.cs",
        "AetherAprs/Services/Concurrency/SerializedWorkQueue.cs",
        "AetherAprs/Services/Configuration/ConfigurationService.cs",
        "AetherAprs/Services/Lifecycle/ApplicationSessionControl.cs",
        "AetherAprs/Services/Lifecycle/PortKeepAliveCoordinator.cs",
        "AetherAprs/Services/Location/LocationCoordinator.cs",
        "AetherAprs/Services/Location/LocationTrackingService.cs",
        "AetherAprs/Services/Maintenance/DatabaseMaintenanceWorker.cs",
        "AetherAprs/Services/Maintenance/StorageHealthMonitor.cs",
        "AetherAprs/Services/Messaging/MessageService.cs",
        "AetherAprs/Services/Packets/PacketIngestPipeline.cs",
        "AetherAprs/Services/Platform/KeepAliveService.cs",
        "AetherAprs/Services/Platform/PermissionRequestQueue.cs",
        "AetherAprs/Services/Ports/DigipeatRouter.cs",
        "AetherAprs/Services/Ports/PortRuntimeTelemetry.cs",
        "AetherAprs/Services/Ports/PortService.cs",
        "AetherAprs/Services/Ports/PortSessionManager.cs",
        "AetherAprs/Services/Ports/SessionCoordinator.cs",
        "AetherAprs/Services/Ports/SessionStateWriter.cs",
        "AetherAprs/Services/Ports/SessionTelemetryIntake.cs",
        "AetherAprs/Services/Transmission/BeaconTransmissionService.cs",
        "AetherAprs/Services/Transmission/OutboundBroadcast.cs",
        // Presentation adapters that report a failed load instead of crashing a page.
        "AetherAprs/Services/UI/IFreeSpaceProvider.cs",
        "AetherAprs/Services/UI/KeyboardInsetsService.cs",
        "AetherAprs/Services/UI/MapTileSourceService.cs",
        "AetherAprs/Services/UI/MbTilesTileSource.cs",
        "AetherAprs/Services/UI/ReceivedBeaconsMapLayerService.cs",
        "AetherAprs/ViewModels/MainViewModel.cs",
        "AetherAprs/ViewModels/Components/AprsSymbolPickerViewModel.cs",
        "AetherAprs/ViewModels/Components/PortItemViewModel.cs",
        "AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs",
        "AetherAprs/ViewModels/Pages/BulletinsViewModel.cs",
        "AetherAprs/ViewModels/Pages/ConversationViewModel.cs",
        "AetherAprs/ViewModels/Pages/DownloadOfflineMapViewModel.cs",
        "AetherAprs/ViewModels/Pages/DynamicBeaconingViewModel.cs",
        "AetherAprs/ViewModels/Pages/HomeViewModel.cs",
        "AetherAprs/ViewModels/Pages/ObjectDetailsViewModel.cs",
        "AetherAprs/ViewModels/Pages/ObjectEditorViewModel.cs",
        "AetherAprs/ViewModels/Pages/ObjectsViewModel.cs",
        "AetherAprs/ViewModels/Pages/PacketDetailsViewModel.cs",
        "AetherAprs/ViewModels/Pages/PacketsViewModel.cs",
        "AetherAprs/ViewModels/Pages/SettingsViewModel.cs",
        "AetherAprs/ViewModels/Pages/SupportViewModel.cs",
        "AetherAprs/Views/MainView.axaml.cs",
        "AetherAprs/Views/Components/AprsSymbolPickerComponent.axaml.cs",
        "AetherAprs/Views/Pages/ConversationPage.axaml.cs",
        "AetherAprs/Views/Pages/MessageTemplatesPage.axaml.cs",
        // Android adapters: a platform call failing is reported, not fatal.
        "AetherAprs.Android/MainActivity.cs",
        "AetherAprs.Android/Services/Platform/AndroidForegroundService.cs",
        "AetherAprs.Android/Services/Platform/AndroidKeystoreSecretProtector.cs",
        "AetherAprs.Android/Services/Platform/AndroidPermissionService.cs",
        "AetherAprs.Android/Services/Platform/AudioRoutePlatformSource.cs",
        "AetherAprs.Android/Services/Platform/AudioStreamService.cs",
        "AetherAprs.Android/Services/Platform/CompassService.cs",
        "AetherAprs.Android/Services/Platform/LocationService.cs",
        "AetherAprs.Android/Services/Transports/BluetoothClassicKissStreamConnector.cs",
        "AetherAprs.Android/Services/Transports/BluetoothKissPreamble.cs",
        "AetherAprs.Android/Services/Transports/BluetoothLeGattDuplexStream.cs",
        "AetherAprs.Android/Services/Transports/BluetoothLeKissStreamConnector.cs",
    ];

    /// <summary>
    /// Physical line budget for one production file (A024). Each entry below is a file
    /// the roadmap lets exceed it until the named split lands; the entry is deleted in
    /// the commit that splits the file.
    /// </summary>
    private const int ProductionLineBudget = 600;

    private static readonly Dictionary<string, string> OversizedFileOwners = new(StringComparer.Ordinal)
    {
        ["AetherAprs/Services/Messaging/MessageService.cs"] = "T-103 splits messaging.",
        ["AetherAprs/Services/Ports/SessionCoordinator.cs"] = "T-102 splits the port lifecycle.",
        ["AetherAprs/Modems/Aprs/AprsInfoFieldParser.cs"] = "T-104 splits the info-field parser.",
        ["AetherAprs/ViewModels/Pages/AddEditPortViewModel.cs"] = "T-105 splits the port editor.",
        ["AetherAprs/Services/UI/ReceivedBeaconsMapLayerService.cs"] = "T-106 splits the map layer.",
        ["AetherAprs.Android/Services/Transports/BluetoothLeGattDuplexStream.cs"] = "T-108 splits the Android head.",
        ["AetherAprs/Modems/Aprs/AprsIsModem.cs"] = "No split scheduled yet; revisit in T-121's dead-code audit.",
        ["AetherAprs/Services/Ports/PortSessionManager.cs"] = "T-102's lifecycle split is its only scheduled shrink.",
        ["AetherAprs/Services/Configuration/ConfigurationService.cs"] = "T-107 splits the configuration service.",
        ["AetherAprs.Android/Services/Platform/AndroidForegroundService.cs"] = "T-108 splits the Android head.",
        ["AetherAprs/ViewModels/Pages/SettingsViewModel.cs"] = "No split scheduled yet; T-099 and T-111 shrink it.",
        ["AetherAprs/Services/Transmission/BeaconTransmissionService.cs"] = "T-096 moves the retry policy out and T-117 removes the async-void handler.",
    };

    /// <summary>
    /// Files permitted to read the activity locator (A025) until T-108 removes the two
    /// remaining reads in favour of the injected prompt host.
    /// </summary>
    private static readonly HashSet<string> ActivityLocatorOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs.Android/Services/Platform/AndroidForegroundService.cs", // T-108
        "AetherAprs.Android/Services/Platform/AndroidPermissionService.cs", // T-108
    ];

    /// <summary>
    /// Files permitted to request a runtime permission (A026). Only the prompt host
    /// inside the activity may call the platform; every other caller goes through
    /// <c>IPermissionService</c>.
    /// </summary>
    private static readonly HashSet<string> PermissionPromptOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs.Android/MainActivity.cs", // ActivityPromptHost.Show
    ];

    /// <summary>
    /// Files permitted to declare an <c>async void</c> method outside <c>Views/</c>
    /// (A027). The beacon handler is the last one; T-117 removes it.
    /// </summary>
    private static readonly HashSet<string> AsyncVoidOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Services/Transmission/BeaconTransmissionService.cs", // T-117
    ];

    /// <summary>
    /// Files permitted to block on a task (A028): a disposal drain, a tile-cache
    /// lookup that runs off the UI thread, and the audio loop teardown. Each has a
    /// Phase 8 task (T-097, T-116, T-119) that removes it.
    /// </summary>
    private static readonly HashSet<string> BlockingBoundaryOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Data/SqliteRuntimeWriter.cs", // T-097, disposal drain
        "AetherAprs/Data/MapTiles/DatabaseTileCache.cs", // T-116
        "AetherAprs.Android/Services/Platform/AudioStreamService.cs", // T-119
    ];

    private static readonly string[] BlockingBoundarySymbols = ["GetAwaiter().GetResult()", "Wait("];

    private const string ActivityLocatorSymbol = "MainActivity.Instance";

    private const string PermissionRequestSymbol = "RequestPermissions(";

    private const string AsyncVoidSymbol = "async void";

    private const string ViewFolder = "AetherAprs/Views/";

    /// <summary>The port and transport discriminators, quoted as stored (A020).</summary>
    private static readonly string[] PortDiscriminatorLiterals =
        ["\"aprs-is\"", "\"kiss\"", "\"afsk\"", "\"icom\"", "\"tcp\"", "\"bt-spp\"", "\"ble\""];

    /// <summary>The only file allowed to contain a port or transport discriminator (A020).</summary>
    private const string PortDiscriminatorOwner = "AetherAprs/Data/Mappers/PortRecordMapper.cs";

    /// <summary>Every rule, in the order it is reported.</summary>
    public static IReadOnlyList<ArchitectureRule> Rules { get; } =
    [
        new ArchitectureRule(
            "A001",
            "Feature and service code must not open a database context or write directly; use the runtime writer and query services.",
            [
                "IDbContextFactory", "AppDbContext", "DbSet<", "Set<", "SaveChanges", "ExecuteDelete", "ExecuteUpdate"
            ],
            PersistenceOwners),

        new ArchitectureRule(
            "A002",
            "Application and service code must not dispatch through Avalonia; inject IUiDispatcher instead.",
            ["Dispatcher.UIThread", "Avalonia.Threading"],
            UiThreadOwners),

        new ArchitectureRule(
            "A003",
            "Production code must log structured events through ILogger, not Debug.WriteLine.",
            ["Debug.WriteLine"],
            new HashSet<string>(StringComparer.Ordinal)),

        new ArchitectureRule(
            "A004",
            "Transport selection belongs to IModemFactory; session and feature code must not construct a modem.",
            ["new AprsIsModem", "new AprsRfModem", "new KissModem", "new AfskModem"],
            ModemConstructionOwners),

        new ArchitectureRule(
            "A005",
            "Running modem sessions are owned by IPortSessionManager; only the factory and that manager may name IPortModem.",
            ["IPortModem"],
            ModemAccessOwners),

        new ArchitectureRule(
            "A006",
            "Sessions start through the coordinator; a bulk start-all path bypasses supervision and backoff.",
            ["StartAllEnabledPortsAsync"],
            new HashSet<string>(StringComparer.Ordinal)),

        new ArchitectureRule(
            "A007",
            "Bounded queues belong to a named owner that also owns the consumer and drop policy.",
            ["Channel.CreateBounded", "Channel.CreateUnbounded"],
            BoundedQueueOwners),

        new ArchitectureRule(
            "A008",
            "Keep-alive transitions are serialized by IKeepAliveService; feature code holds a reason instead of driving the platform foreground service.",
            ["IForegroundService"],
            ForegroundServiceOwners),

        new ArchitectureRule(
            "A009",
            "Settings documents exist only while the configuration adapter binds values; every other caller reads the immutable snapshot.",
            [
                "AppSettingsDocument", "AprsSettingsDocument", "MapSettingsDocument",
                "MessageTemplatesSettingsDocument", "MessageTemplateDocument"
            ],
            SettingsDocumentOwners),

        new ArchitectureRule(
            "A010",
            "Startup steps are declared once, in the composition root, so the startup order stays reviewable.",
            ["new StartupStep("],
            StartupSequenceOwners),

        new ArchitectureRule(
            "A011",
            "Only the composition root builds a service provider, so every registration is validated in one place.",
            ["BuildServiceProvider"],
            ContainerOwners),

        new ArchitectureRule(
            "A012",
            "Dependencies arrive through constructor injection; a static service accessor hides them from validation and from the caller.",
            ["App.GetService", "ServiceProviderFactory.ServiceProvider"],
            new HashSet<string>(StringComparer.Ordinal)),

        new ArchitectureRule(
            "A013",
            "Android code logs through ILogger; the logcat provider is the only place that names Android.Util.Log.",
            ["Android.Util.Log"],
            AndroidLogcatOwners),

        new ArchitectureRule(
            "A021",
            "A string-keyed dictionary is not a model; convert it to a record at the serialization edge (A021).",
            ["Dictionary<string,", "IReadOnlyDictionary<string,"],
            StringKeyedDictionaryOwners),

        new ArchitectureRule(
            "A022",
            "Reflection dispatch and object-typed payloads belong to the composition root, the JSON context and the storage mappers (A022).",
            ["dynamic", "Activator.CreateInstance", "Type.GetType", "typeof(", "<object"],
            RuntimeTypeDispatchOwners),

        new ArchitectureRule(
            "A023",
            "A catch-all is a named resilience boundary; a new file converts the failure to a domain result instead (A023).",
            ["catch (Exception"],
            ExceptionBoundaryOwners)
    ];

    /// <summary>Scans the live production tree.</summary>
    public static IReadOnlyList<ArchitectureViolation> Scan() =>
        Scan(SourceScanner.ReadProductionSources());

    /// <summary>
    /// Android components the platform can start on behalf of another application.
    /// </summary>
    private static readonly string[] AndroidComponentAttributes = ["Activity", "Service", "Receiver"];

    private const string PendingIntentSymbol = "PendingIntent.Get";

    /// <summary>
    /// A wake lock acquisition without a timeout. The platform counts the lease as
    /// held until the process releases it, so a service that dies holding one keeps
    /// the CPU awake.
    /// </summary>
    private const string UnboundedWakeLockAcquire = ".Acquire()";

    /// <summary>
    /// The Bluetooth adapter folder. Scan results there are used to address a TNC,
    /// never to work out where the device is, which is what the manifest claims.
    /// </summary>
    private const string AndroidBluetoothPath = "AetherAprs.Android/Services/Bluetooth/";

    /// <summary>
    /// Permission element in the Android manifest that carries the scan claim.
    /// </summary>
    private const string BluetoothScanPermission = "android.permission.BLUETOOTH_SCAN";

    /// <summary>
    /// Scans the Android entry points for declared exports, immutable pending
    /// intents and unbounded wake locks.
    /// </summary>
    /// <remarks>
    /// These are text rules rather than symbol rules because the defect is a missing
    /// argument: a component that omits <c>Exported</c> still compiles, a pending
    /// intent that omits <c>Immutable</c> still works until another application
    /// rewrites its extras, and a wake lock without a timeout still compiles and
    /// passes review while draining the battery.
    /// </remarks>
    public static IReadOnlyList<ArchitectureViolation> ScanAndroidIntentSurface(IEnumerable<ScannedSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        List<ArchitectureViolation> violations = [];

        foreach (ScannedSource source in sources)
        {
            if (!string.Equals(source.Project, "AetherAprs.Android", StringComparison.Ordinal))
            {
                continue;
            }

            string text = SourceTextStripper.StripCommentsAndLiterals(source.Text);

            foreach (string attribute in AndroidComponentAttributes)
            {
                string anchor = $"[{attribute}(";
                int index = text.IndexOf(anchor, StringComparison.Ordinal);
                while (index >= 0)
                {
                    int end = FindClosingParenthesis(text, index + anchor.Length - 1);
                    string declaration = end < 0 ? text[index..] : text[index..end];
                    if (!declaration.Contains("Exported", StringComparison.Ordinal))
                    {
                        violations.Add(new ArchitectureViolation(
                            "A014", source.RelativePath, source.TypeName, anchor));
                    }

                    index = end < 0 ? -1 : text.IndexOf(anchor, end, StringComparison.Ordinal);
                }
            }

            int pendingIndex = text.IndexOf(PendingIntentSymbol, StringComparison.Ordinal);
            while (pendingIndex >= 0)
            {
                int statementEnd = text.IndexOf(';', pendingIndex);
                string call = statementEnd < 0 ? text[pendingIndex..] : text[pendingIndex..statementEnd];
                if (!call.Contains("Immutable", StringComparison.Ordinal))
                {
                    int nameEnd = call.IndexOf('(', StringComparison.Ordinal);
                    violations.Add(new ArchitectureViolation(
                        "A015",
                        source.RelativePath,
                        source.TypeName,
                        nameEnd < 0 ? PendingIntentSymbol : call[..nameEnd]));
                }

                pendingIndex = statementEnd < 0
                    ? -1
                    : text.IndexOf(PendingIntentSymbol, statementEnd, StringComparison.Ordinal);
            }

            int acquireIndex = text.IndexOf(UnboundedWakeLockAcquire, StringComparison.Ordinal);
            while (acquireIndex >= 0)
            {
                violations.Add(new ArchitectureViolation(
                    "A016", source.RelativePath, source.TypeName, UnboundedWakeLockAcquire));

                acquireIndex = text.IndexOf(
                    UnboundedWakeLockAcquire,
                    acquireIndex + UnboundedWakeLockAcquire.Length,
                    StringComparison.Ordinal);
            }
        }

        return violations;
    }

    /// <summary>
    /// Symbols that would let a Bluetooth advertisement become a position.
    /// </summary>
    private static readonly string[] LocationFromScanSymbols = ["Android.Locations", "LocationManager"];

    /// <summary>
    /// Scans the Android Bluetooth adapter for location APIs.
    /// </summary>
    /// <remarks>
    /// The manifest declares <c>neverForLocation</c> on the Bluetooth scan
    /// permission, which lets the application scan without the location
    /// permission. That claim holds only while nothing in the adapter resolves a
    /// position from an advertisement, so the claim and the code behind it are
    /// asserted together instead of being recorded in a document alone.
    /// </remarks>
    public static IReadOnlyList<ArchitectureViolation> ScanAndroidBluetoothLocationUse(
        IEnumerable<ScannedSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        List<ArchitectureViolation> violations = [];

        foreach (ScannedSource source in sources)
        {
            if (!source.RelativePath.StartsWith(AndroidBluetoothPath, StringComparison.Ordinal))
            {
                continue;
            }

            string text = SourceTextStripper.StripCommentsAndLiterals(source.Text);
            foreach (string symbol in LocationFromScanSymbols)
            {
                if (text.Contains(symbol, StringComparison.Ordinal))
                {
                    violations.Add(new ArchitectureViolation(
                        "A017", source.RelativePath, source.TypeName, symbol));
                }
            }
        }

        return violations;
    }

    /// <summary>
    /// Scans the Android manifest for the Bluetooth scan claim.
    /// </summary>
    /// <remarks>
    /// A manifest is not compiled code, so the claim can disappear in a merge
    /// without a test failing. The permission must be declared and every
    /// declaration must carry <c>neverForLocation</c>.
    /// </remarks>
    public static IReadOnlyList<ArchitectureViolation> ScanAndroidManifest(
        string manifestText,
        string relativePath = "AetherAprs.Android/Properties/AndroidManifest.xml")
    {
        ArgumentNullException.ThrowIfNull(manifestText);
        List<ArchitectureViolation> violations = [];
        int declared = 0;

        int index = manifestText.IndexOf(BluetoothScanPermission, StringComparison.Ordinal);
        while (index >= 0)
        {
            declared++;
            int end = manifestText.IndexOf('>', index);
            string element = end < 0 ? manifestText[index..] : manifestText[index..end];
            if (!element.Contains("neverForLocation", StringComparison.Ordinal))
            {
                violations.Add(new ArchitectureViolation(
                    "A018", relativePath, "AndroidManifest", BluetoothScanPermission));
            }

            index = end < 0
                ? -1
                : manifestText.IndexOf(BluetoothScanPermission, end, StringComparison.Ordinal);
        }

        if (declared == 0)
        {
            violations.Add(new ArchitectureViolation(
                "A018", relativePath, "AndroidManifest", BluetoothScanPermission));
        }

        return violations;
    }

    /// <summary>
    /// Permissions the foreground service and its notification depend on at runtime.
    /// </summary>
    /// <remarks>
    /// A missing declaration is not a compile error: the service still builds and
    /// only fails on a device, when the platform refuses to promote the process or
    /// the notification is never shown. Reading the manifest catches it in CI, where
    /// no device is attached to catch it at runtime.
    /// </remarks>
    private static readonly string[] RequiredServicePermissions =
    [
        "android.permission.FOREGROUND_SERVICE",
        "android.permission.POST_NOTIFICATIONS",
    ];

    /// <summary>
    /// Scans the Android manifest for the permissions the foreground service depends on.
    /// </summary>
    /// <param name="manifestText">The manifest document to inspect.</param>
    /// <param name="relativePath">The manifest path reported in a violation.</param>
    /// <returns>One violation per permission that is not declared.</returns>
    public static IReadOnlyList<ArchitectureViolation> ScanAndroidManifestPermissions(
        string manifestText,
        string relativePath = "AetherAprs.Android/Properties/AndroidManifest.xml")
    {
        ArgumentNullException.ThrowIfNull(manifestText);
        List<ArchitectureViolation> violations = [];

        foreach (string permission in RequiredServicePermissions)
        {
            string declaration = $"android:name=\"{permission}\"";
            if (!manifestText.Contains(declaration, StringComparison.Ordinal))
            {
                violations.Add(new ArchitectureViolation(
                    "A019", relativePath, "AndroidManifest", permission));
            }
        }

        return violations;
    }

    /// <summary>
    /// Finds the Phase 0 rules that are not a plain symbol rule: the stored port
    /// discriminators (A020), the file-size budget (A024) and the activity, prompt,
    /// async and blocking containment rules (A025 to A028).
    /// </summary>
    private static IEnumerable<ArchitectureViolation> FindPhase0Violations(ScannedSource source, string stripped)
    {
        if (!string.Equals(source.RelativePath, PortDiscriminatorOwner, StringComparison.Ordinal))
        {
            string code = StripComments(source.Text);
            foreach (string literal in PortDiscriminatorLiterals)
            {
                if (code.Contains(literal, StringComparison.Ordinal))
                {
                    yield return new ArchitectureViolation("A020", source.RelativePath, source.TypeName, literal);
                }
            }
        }

        int lines = CountPhysicalLines(source.Text);
        if (lines > ProductionLineBudget && !OversizedFileOwners.ContainsKey(source.RelativePath))
        {
            yield return new ArchitectureViolation(
                "A024", source.RelativePath, source.TypeName, $"{lines} lines (budget {ProductionLineBudget})");
        }

        if (!ActivityLocatorOwners.Contains(source.RelativePath)
            && SourceSymbolSearch.Contains(stripped, ActivityLocatorSymbol))
        {
            yield return new ArchitectureViolation("A025", source.RelativePath, source.TypeName, ActivityLocatorSymbol);
        }

        if (!PermissionPromptOwners.Contains(source.RelativePath)
            && SourceSymbolSearch.Contains(stripped, PermissionRequestSymbol))
        {
            yield return new ArchitectureViolation("A026", source.RelativePath, source.TypeName, PermissionRequestSymbol);
        }

        if (!AsyncVoidOwners.Contains(source.RelativePath)
            && !source.RelativePath.StartsWith(ViewFolder, StringComparison.Ordinal)
            && SourceSymbolSearch.Contains(stripped, AsyncVoidSymbol))
        {
            yield return new ArchitectureViolation("A027", source.RelativePath, source.TypeName, AsyncVoidSymbol);
        }

        if (!BlockingBoundaryOwners.Contains(source.RelativePath))
        {
            foreach (string symbol in BlockingBoundarySymbols)
            {
                if (SourceSymbolSearch.Contains(stripped, symbol))
                {
                    yield return new ArchitectureViolation("A028", source.RelativePath, source.TypeName, symbol);
                }
            }
        }
    }

    /// <summary>Counts physical lines, ignoring a final newline.</summary>
    private static int CountPhysicalLines(string text)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        int lines = 1;
        foreach (char value in text)
        {
            if (value == '\n')
            {
                lines++;
            }
        }

        return text[^1] == '\n' ? lines - 1 : lines;
    }

    /// <summary>
    /// Removes comments but keeps string literal contents, so a rule about a stored
    /// discriminator can see the literal while prose that mentions it is ignored.
    /// </summary>
    internal static string StripComments(string source)
    {
        StringBuilder result = new(source.Length);
        int index = 0;
        while (index < source.Length)
        {
            char current = source[index];
            char next = index + 1 < source.Length ? source[index + 1] : '\0';

            if (current == '/' && next == '/')
            {
                while (index < source.Length && source[index] is not ('\n' or '\r'))
                {
                    index++;
                }

                result.Append(' ');
                continue;
            }

            if (current == '/' && next == '*')
            {
                index += 2;
                while (index < source.Length - 1 && !(source[index] == '*' && source[index + 1] == '/'))
                {
                    index++;
                }

                index = Math.Min(index + 2, source.Length);
                result.Append(' ');
                continue;
            }

            if (current == '"')
            {
                int end = SkipStringLiteral(source, index);
                result.Append(source, index, end - index);
                index = end;
                continue;
            }

            result.Append(current);
            index++;
        }

        return result.ToString();
    }

    private static int SkipStringLiteral(string source, int index)
    {
        bool verbatim = index > 0 && source[index - 1] == '@';
        index++;
        while (index < source.Length)
        {
            char current = source[index];
            if (verbatim && current == '"')
            {
                if (index + 1 < source.Length && source[index + 1] == '"')
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

            if (!verbatim && current == '\\')
            {
                index += 2;
                continue;
            }

            if (!verbatim && current == '"')
            {
                return index + 1;
            }

            index++;
        }

        return source.Length;
    }

    /// <summary>The class attribute that marks a page's own scroll surface (A029).</summary>
    private const string PageContentClass = "Classes=\"PageContent\"";

    /// <summary>
    /// Files permitted to put the page-content class on a raw scroll viewer (A029).
    /// The shared surface owns the class; the seven pages that still declare their own
    /// surface move onto it in T-109.
    /// </summary>
    private static readonly HashSet<string> PageContentOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/Views/Components/ScrollablePageContent.axaml", // the shared surface
        "AetherAprs/Views/Pages/BulletinsPage.axaml", // T-109
        "AetherAprs/Views/Pages/DynamicBeaconingPage.axaml", // T-109
        "AetherAprs/Views/Pages/MessagesPage.axaml", // T-109
        "AetherAprs/Views/Pages/MessageTemplatesPage.axaml", // T-109
        "AetherAprs/Views/Pages/ObjectsPage.axaml", // T-109
        "AetherAprs/Views/Pages/PortsPage.axaml", // T-109
        "AetherAprs/Views/Pages/SupportPage.axaml", // T-109
    ];

    /// <summary>
    /// Files permitted to declare a converter in their own resources (A030). The one
    /// home is <c>App.axaml</c>; the three pages below move onto it in T-111.
    /// </summary>
    private static readonly HashSet<string> PageConverterOwners =
    [
        with(StringComparer.Ordinal),
        "AetherAprs/App.axaml", // the one converter home
        "AetherAprs/Views/Pages/AddEditPortPage.axaml", // T-111
        "AetherAprs/Views/Pages/ObjectDetailsPage.axaml", // T-111
        "AetherAprs/Views/Pages/SettingsPage.axaml", // T-111
    ];

    /// <summary>A converter declared as an element inside a resources block (A030).</summary>
    private static readonly Regex ConverterElement = new(
        @"<(?:[A-Za-z_][\w.]*:)?[A-Za-z_]\w*Converter\b",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Scans AXAML for the two presentation rules: a page must not own a raw
    /// <c>ScrollViewer</c> with the page-content class (A029), and a converter must be
    /// declared in <c>App.axaml</c> rather than in a page's resources (A030).
    /// </summary>
    public static IReadOnlyList<ArchitectureViolation> ScanPresentationSurface(IEnumerable<ScannedSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        List<ArchitectureViolation> violations = [];

        foreach (ScannedSource source in sources)
        {
            string text = source.Text;

            int scroller = text.IndexOf("<ScrollViewer", StringComparison.Ordinal);
            while (scroller >= 0)
            {
                int end = text.IndexOf('>', scroller);
                string tag = end < 0 ? text[scroller..] : text[scroller..end];
                if (tag.Contains(PageContentClass, StringComparison.Ordinal)
                    && !PageContentOwners.Contains(source.RelativePath))
                {
                    violations.Add(new ArchitectureViolation(
                        "A029", source.RelativePath, source.TypeName, PageContentClass));
                }

                scroller = end < 0 ? -1 : text.IndexOf("<ScrollViewer", end, StringComparison.Ordinal);
            }

            int resources = text.IndexOf("<UserControl.Resources>", StringComparison.Ordinal);
            if (resources < 0)
            {
                continue;
            }

            int resourcesEnd = text.IndexOf("</UserControl.Resources>", resources, StringComparison.Ordinal);
            string block = resourcesEnd < 0 ? text[resources..] : text[resources..resourcesEnd];
            Match match = ConverterElement.Match(block);
            if (match.Success && !PageConverterOwners.Contains(source.RelativePath))
            {
                violations.Add(new ArchitectureViolation(
                    "A030", source.RelativePath, source.TypeName, match.Value));
            }
        }

        return violations;
    }

    /// <summary>Reads the shipped AXAML files, for the presentation rules.</summary>
    public static IReadOnlyList<ScannedSource> ReadPresentationSources()
    {
        string root = SourceScanner.FindRepositoryRoot();
        string directory = Path.Combine(root, "AetherAprs");
        if (!Directory.Exists(directory))
        {
            return [];
        }

        List<ScannedSource> sources = [];
        foreach (string file in Directory.EnumerateFiles(directory, "*.axaml", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
                || relative.Contains("/bin/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            sources.Add(new ScannedSource(relative, File.ReadAllText(file)));
        }

        return sources;
    }

    private static int FindClosingParenthesis(string text, int openIndex)
    {
        int depth = 0;
        for (int index = openIndex; index < text.Length; index++)
        {
            if (text[index] == '(')
            {
                depth++;
            }
            else if (text[index] == ')' && --depth == 0)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>Scans an explicit set of sources, so rules can be unit-tested in isolation.</summary>
    public static IReadOnlyList<ArchitectureViolation> Scan(IEnumerable<ScannedSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        List<ArchitectureViolation> violations = [];

        foreach (ScannedSource source in sources)
        {
            ScannedSource probe = source with { Text = SourceTextStripper.StripCommentsAndLiterals(source.Text) };

            foreach (ArchitectureRule rule in Rules)
            {
                if (rule.IsAllowed(source))
                {
                    continue;
                }

                violations.AddRange(rule.FindViolations(probe)
                    .Select(symbol => new ArchitectureViolation(rule.Id, source.RelativePath, source.TypeName, symbol)));
            }

            violations.AddRange(FindPhase0Violations(source, probe.Text));
        }

        return violations;
    }
}
