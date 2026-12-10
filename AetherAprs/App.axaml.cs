// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
#if DEBUG
using System.Net;
using System.Runtime.CompilerServices;
#endif
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Data;
using AetherAprs.Data.MapTiles;
using AetherAprs.Factories;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Startup;
using AetherAprs.Services.UI;
using AetherAprs.ViewModels;
using AetherAprs.Views;

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

#if DEBUG
using AvaloniaUI.DiagnosticsSupport;

#endif
using Avalonia.Markup.Xaml;

using Mapsui.Tiling;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AetherAprs;

public partial class App : Application, IDisposable
{
#if DEBUG
    /// <summary>
    /// The HTTP port the Avalonia Developer Tools listen on unless told otherwise.
    /// </summary>
    private const int DeveloperToolsPort = 29414;
#endif

    // Ignore the warning about the property being non-nullable, as it will
    // be initialized in OnFrameworkInitializationCompleted.
    public IServiceProvider ServiceProvider { get; private set; } = null!;
    private ILogger<App>? _logger;
    private readonly CancellationTokenSource _shutdownCts = new();
    private bool _disposed;

    /// <summary>
    /// This method is intended to be overridden in platform-specific
    /// implementations of the App class to replace core service registrations.
    /// </summary>
    /// <param name="serviceOverrides">
    /// The explicit replacement protocol. A platform calls
    /// <see cref="CoreServiceOverrides.Replace{TService, TImplementation}"/> for
    /// every core service it implements itself.
    /// </param>
    protected virtual void OverrideCoreServices(CoreServiceOverrides serviceOverrides)
    {
        // This method can be overridden in platform-specific implementations of
        // the App class to replace core services with platform-specific
        // implementations.
    }

    /// <summary>
    /// This method is intended to be overridden in platform-specific
    /// implementations of the App class to add platform-specific services.
    /// </summary>
    /// <param name="services">The service collection to register services in.</param>
    protected virtual void RegisterPlatformServices(IServiceCollection services)
    {
        // This method can be overridden in platform-specific implementations of
        // the App class to register platform-specific services.
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        // Developer Tools are a debug-only aid. They are attached on every supported
        // platform; only release builds compile the call out entirely.
        AttachDeveloperToolsSafely();
#endif
    }

#if DEBUG
    /// <summary>
    /// Attaches the Avalonia Developer Tools and never lets a failure stop startup.
    /// </summary>
    /// <remarks>
    /// The attach is kept out of line so that a platform which does not carry the
    /// diagnostics assembly cannot fail while JIT-compiling <see cref="Initialize"/>:
    /// Mono resolves the type references of a method when it compiles it, not when the
    /// call is reached.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AttachDeveloperToolsSafely()
    {
        try
        {
            this.AttachDeveloperTools(options =>
            {
                // A phone has no F12 key, so the tools connect while the application
                // starts. The attach itself never waits: when no Dev Tools process is
                // listening, the application keeps running without one.
                options.ConnectOnStartup = true;

                if (OperatingSystem.IsAndroid())
                {
                    // `adb reverse tcp:29414 tcp:29414` forwards the device's loopback
                    // port to the machine running avdt. The documented 10.0.2.2 alias
                    // only reaches the host from an emulator, so loopback is the address
                    // that works for a phone and an emulator alike; the manifest permits
                    // cleartext for it.
                    options.Protocol = DeveloperToolsProtocol.CreateHttp(IPAddress.Loopback, DeveloperToolsPort);
                }
            });
        }
        catch
        {
            // Reaching the Dev Tools process is optional: a debug build must still run
            // when the developer is not attached to it.
        }
    }
#endif

    private MainView CreateMainView() => new()
    {
        DataContext = ServiceProvider.GetRequiredService<MainViewModel>()
    };

    /// <summary>
    /// Creates the platform bootstrap that resolves application data directories.
    /// </summary>
    /// <remarks>
    /// The container cannot be built before these paths are known: the settings
    /// file and the database live in them. Platforms with sandboxed or external
    /// storage override this to return their own provider instead of resolving one
    /// from a throwaway container.
    /// </remarks>
    /// <returns>The app-data provider for this platform.</returns>
    protected virtual IAppDataDirProviderService CreateAppDataDirProvider() =>
        new AppDataDirProviderService();

    public override void OnFrameworkInitializationCompleted()
    {
        // Configure dependency injection
        ServiceProvider = ServiceProviderFactory.CreateServiceProvider(
            CreateAppDataDirProvider(),
            RegisterPlatformServices,
            OverrideCoreServices);

        // Get logger after service provider is initialized
        _logger = ServiceProvider.GetRequiredService<ILogger<App>>();

        // Log unhandled exceptions that would otherwise vanish (fire-and-forget
        // failures outside guarded helpers, background thread crashes, etc.).
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        Localization.UiCulture.Apply(ServiceProvider.GetRequiredService<IUiCultureProvider>().GetUiCulture());

        // Apply the persisted color theme before the main view is created so the
        // correct light/dark palette is in effect from the first frame.
        ApplyRequestedThemeVariant();

        // Creating the main view reads persisted configuration, so the schema must
        // exist before the platform asks for it. The startup sequence reports this
        // step again; AppSavedDataInitializer is a one-way latch, so the second
        // call is a no-op.
        ServiceProvider.GetRequiredService<AppSavedDataInitializer>().Initialize();

        // Route the map tile cache through the application database before any
        // tile layer is created. There is no cache directory and no .nomedia
        // marker: cached tiles are rows, not image files.
        OpenStreetMap.DefaultCache = ServiceProvider.GetRequiredService<DatabaseTileCache>();

        if (ApplicationLifetime is IActivityApplicationLifetime singleViewFactoryApplicationLifetime)
        {
            singleViewFactoryApplicationLifetime.MainViewFactory = CreateMainView;
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
        {
            singleViewPlatform.MainView = CreateMainView();
        }

        IApplicationStartup startup = ServiceProvider.GetRequiredService<IApplicationStartup>();
        _ = RunStartupAsync(startup);

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Runs the ordered startup sequence and logs the outcome.
    /// </summary>
    /// <param name="startup">The sequence to run.</param>
    private async Task RunStartupAsync(IApplicationStartup startup)
    {
        try
        {
            StartupReport report = await startup.RunAsync(_shutdownCts.Token).ConfigureAwait(false);

            if (!report.Succeeded && !report.WasCancelled)
            {
                _logger?.LogWarning("Startup stopped at step {Step}.", report.Failure?.Name);
            }
        }
        catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested)
        {
            _logger?.LogInformation("Application startup cancelled during shutdown");
        }
        catch (Exception exception)
        {
            _logger?.LogError(exception, "Application startup failed");
        }
    }

    /// <summary>
    /// Applies the persisted theme mode to the application's requested theme variant.
    /// </summary>
    private void ApplyRequestedThemeVariant()
    {
        ThemeMode themeMode = ServiceProvider.GetRequiredService<IConfigurationService>().Current.Theme;
        ServiceProvider.GetRequiredService<IThemeService>().Apply(themeMode);
    }

    private void OnAppDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            _logger?.LogCritical(exception, "Unhandled non-UI exception (terminating: {IsTerminating})", e.IsTerminating);
        }
        else
        {
            _logger?.LogCritical("Unhandled non-UI exception of unknown type (terminating: {IsTerminating})", e.IsTerminating);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        // Mark observed so the process is not crashed by default policy; the
        // failures are still logged for diagnostics.
        e.SetObserved();
        _logger?.LogError(e.Exception, "Unobserved task exception");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        AppDomain.CurrentDomain.UnhandledException -= OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;

        // A burst still waiting for a window that will never come is released by the
        // gate's own teardown rather than left to the shutdown token.
        ServiceProvider?.GetService<HostPermissionPromptGate>()?.Dispose();

        _shutdownCts.Cancel();
        _shutdownCts.Dispose();

        // The built provider implements IDisposable; dispose hosted services
        // and other disposables registered in the container.
        if (ServiceProvider is IDisposable disposableProvider)
        {
            disposableProvider.Dispose();
        }

        GC.SuppressFinalize(this);
    }
}
