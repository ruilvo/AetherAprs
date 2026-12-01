// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration.Settings;
using AetherAprs.Localization;
using AetherAprs.Models;
using AetherAprs.Models.Aprs;
using AetherAprs.Services.Beaconing;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.UI;
using AetherAprs.ViewModels.Components;
using AetherAprs.ViewModels.Validation;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

namespace AetherAprs.ViewModels.Pages;

public partial class SettingsViewModel : ViewModelBase, IPageLoadable, IDisposable
{
    // NOTE: SettingsViewModel is registered as a Singleton in ServiceProviderFactory.
    // IDisposable is implemented to allow proper cleanup during testing or if the registration
    // is changed to Transient in the future. In production, singletons are not disposed by
    // the DI container until app shutdown, so Dispose() is primarily for testing scenarios.
    private readonly IConfigurationService _configurationService;
    private readonly INavigationService _navigationService;
    private readonly IThemeService? _themeService;
    private readonly IBeaconService? _beaconService;
    private readonly ILogger<SettingsViewModel>? _logger;
    private bool _disposed;
    private readonly bool _isInitializing = true;

    /// <summary>
    /// Delay between the last keystroke in a text field and the save it triggers, so
    /// typing a callsign or a comment does not rewrite the settings file per character.
    /// Toggles and pickers save immediately.
    /// </summary>
    private static readonly TimeSpan _textSaveDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// Cancels the debounced text save that a newer keystroke superseded.
    /// </summary>
    private CancellationTokenSource? _pendingTextSave;

    // Every field below is populated from the published snapshot in the constructor.
    // They carry no initializer on purpose: a default written here would be a second
    // place a setting's value is decided, and the two could disagree (which is how the
    // message retry count came to show 5 in the editor while the file said 3).
    [ObservableProperty]
    public partial string Callsign { get; set; }

    [ObservableProperty]
    public partial AprsSsid Ssid { get; set; }

    [ObservableProperty]
    public partial string SymbolTableCharacter { get; set; }

    [ObservableProperty]
    public partial string SymbolCodeCharacter { get; set; }

    [ObservableProperty]
    public partial string? SymbolOverlayCharacter { get; set; }

    [ObservableProperty]
    public partial AprsSymbolPickerViewModel SymbolPicker { get; set; }

    [ObservableProperty]
    public partial Configuration.PacketDisplayTimeRange DisplayTimeRange { get; set; }

    [ObservableProperty]
    public partial int CustomDisplayTimeRangeHours { get; set; }

    [ObservableProperty]
    public partial int PacketRetentionDays { get; set; }

    [ObservableProperty]
    public partial int PacketRetentionMaxRows { get; set; }

    [ObservableProperty]
    public partial bool LoadHistoryOnStartup { get; set; }

    [ObservableProperty]
    public partial Configuration.ThemeMode Theme { get; set; }

    [ObservableProperty]
    public partial Configuration.TileSourceType TileSource { get; set; }

    [ObservableProperty]
    public partial string? MbTilesFilePath { get; set; }

    [ObservableProperty]
    public partial bool EnableDigipeater { get; set; }

    [ObservableProperty]
    public partial bool DigipeaterInsertCallsign { get; set; }

    [ObservableProperty]
    public partial bool EnableAprsIsToRfGate { get; set; }

    [ObservableProperty]
    public partial string? AprsIsToRfAllowlist { get; set; }

    [ObservableProperty]
    public partial bool EnableRfToAprsIsGate { get; set; }

    [ObservableProperty]
    public partial int MessageMaxRetries { get; set; }

    [ObservableProperty]
    public partial int MessageRetryTimeoutSeconds { get; set; }

    [ObservableProperty]
    public partial int MessageExpiryMinutes { get; set; }

    [ObservableProperty]
    public partial bool ShowMessageTextInNotifications { get; set; }

    [ObservableProperty]
    public partial bool AutoAcknowledgeMessages { get; set; }

    [ObservableProperty]
    public partial string? BeaconComment { get; set; }

    /// <summary>
    /// Gets the localized description of which comment the next scheduled beacon
    /// will send, so the default field below cannot be mistaken for the value that
    /// is actually transmitted.
    /// </summary>
    [ObservableProperty]
    public partial string BeaconCommentPrecedence { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? DigipeaterPath { get; set; }

    [ObservableProperty]
    public partial bool DigipeaterRespondToWide1 { get; set; }

    [ObservableProperty]
    public partial bool DigipeaterRespondToWide2 { get; set; }

    [ObservableProperty]
    public partial bool DigipeaterRespondToTrace { get; set; }

    [ObservableProperty]
    public partial PositionFormat PositionFormat { get; set; }

    public Configuration.PacketDisplayTimeRange[] AvailableTimeRanges { get; } =
        Enum.GetValues<Configuration.PacketDisplayTimeRange>();

    /// <summary>
    /// The localized validation message for the Internet-to-RF allowlist, or
    /// <see langword="null"/> while the field is valid. The view binds it next to the
    /// text box so an entry the policy would ignore is shown before it is saved.
    /// </summary>
    public string? AprsIsToRfAllowlistErrorMessage => FirstError(nameof(AprsIsToRfAllowlist));

    /// <summary>Gets the validation message shown under the default beacon comment field.</summary>
    public string? BeaconCommentErrorMessage => FirstError(nameof(BeaconComment));

    /// <summary>Gets the validation message shown under the digipeater path field.</summary>
    public string? DigipeaterPathErrorMessage => FirstError(nameof(DigipeaterPath));

    /// <summary>Gets the validation message shown under the offline map path field.</summary>
    public string? MbTilesFilePathErrorMessage => FirstError(nameof(MbTilesFilePath));

    private string? FirstError(string propertyName) =>
        GetErrors(propertyName)
            .Cast<string>()
            .FirstOrDefault(message => !string.IsNullOrWhiteSpace(message));

    /// <summary>
    /// Gets the hints the numeric fields show while they are empty.
    /// </summary>
    public SettingsHints Hints { get; } = new();

    public PositionFormat[] AvailablePositionFormats { get; } =
        Enum.GetValues<PositionFormat>();

    public AprsSsid[] AvailableSsids { get; } =
        Enum.GetValues<AprsSsid>();

    public Configuration.TileSourceType[] AvailableTileSources { get; } =
        Enum.GetValues<Configuration.TileSourceType>();

    public Configuration.ThemeMode[] AvailableThemes { get; } =
        Enum.GetValues<Configuration.ThemeMode>();

    public SettingsViewModel(
        IConfigurationService configurationService,
        INavigationService navigationService,
        AprsSymbolPickerViewModel aprsSymbolPicker,
        IThemeService? themeService = null,
        IBeaconService? beaconService = null,
        ILogger<SettingsViewModel>? logger = null)
    {
        _configurationService = configurationService;
        _navigationService = navigationService;
        _logger = logger;
        _themeService = themeService;
        _beaconService = beaconService;
        SymbolPicker = aprsSymbolPicker;

        AppSettings settings = _configurationService.Current;
        AprsSettings aprs = settings.Aprs;
        Callsign = aprs.Callsign;
        Ssid = aprs.Ssid;
        SymbolTableCharacter = aprs.SymbolTable.ToChar().ToString();
        SymbolCodeCharacter = aprs.SymbolCode.ToChar().ToString();
        SymbolOverlayCharacter = aprs.SymbolOverlay?.ToChar().ToString();
        DisplayTimeRange = aprs.DisplayTimeRange;
        CustomDisplayTimeRangeHours = aprs.CustomDisplayTimeRangeHours;
        PacketRetentionDays = aprs.PacketRetentionDays;
        PacketRetentionMaxRows = aprs.PacketRetentionMaxRows;
        LoadHistoryOnStartup = aprs.LoadHistoryOnStartup;
        EnableDigipeater = aprs.EnableDigipeater;
        DigipeaterInsertCallsign = aprs.DigipeaterInsertCallsign;
        EnableAprsIsToRfGate = aprs.EnableAprsIsToRfGate;
        AprsIsToRfAllowlist = aprs.AprsIsToRfAllowlist ?? string.Empty;
        EnableRfToAprsIsGate = aprs.EnableRfToAprsIsGate;
        MessageMaxRetries = aprs.MessageMaxRetries;
        MessageRetryTimeoutSeconds = aprs.MessageRetryTimeoutSeconds;
        MessageExpiryMinutes = aprs.MessageExpiryMinutes;
        ShowMessageTextInNotifications = aprs.ShowMessageTextInNotifications;
        AutoAcknowledgeMessages = aprs.AutoAcknowledgeMessages;
        BeaconComment = aprs.BeaconComment;
        PositionFormat = aprs.PositionFormat;
        DigipeaterPath = aprs.DigipeaterPath;
        DigipeaterRespondToWide1 = aprs.DigipeaterRespondToWide1;
        DigipeaterRespondToWide2 = aprs.DigipeaterRespondToWide2;
        DigipeaterRespondToTrace = aprs.DigipeaterRespondToTrace;

        TileSource = settings.Map.TileSource;
        MbTilesFilePath = settings.Map.MbTilesFilePath;
        Theme = settings.Theme;

        _logger?.LogDebug("Loaded from config: Table={Table}, Code={Code}, Overlay={Overlay}",
            SymbolTableCharacter, SymbolCodeCharacter, SymbolOverlayCharacter);

        // Suppress symbol picker notifications during initialization to prevent async preview updates
        // from triggering property changed events that would overwrite our loaded settings
        SymbolPicker.BeginSuppressNotifications();

        // Initialize symbol picker with settings values
        SymbolPicker.TableCharacter = SymbolTableCharacter;
        SymbolPicker.CodeCharacter = SymbolCodeCharacter;
        SymbolPicker.OverlayCharacter = SymbolOverlayCharacter;

        _logger?.LogDebug("Set in SymbolPicker: Table={Table}, Code={Code}, Overlay={Overlay}",
            SymbolPicker.TableCharacter, SymbolPicker.CodeCharacter, SymbolPicker.OverlayCharacter);

        // Resume notifications and update previews
        SymbolPicker.EndSuppressNotifications();

        // Sync symbol picker changes back to settings (subscribe AFTER initialization)
        SymbolPicker.PropertyChanged += OnSymbolPickerPropertyChanged;

        RefreshBeaconCommentPrecedence();

        // Initialization complete - enable auto-save AFTER everything is set up
        _isInitializing = false;
    }

    /// <summary>
    /// Refreshes the value the beacon page owns, which may have changed while this
    /// page was off screen. The shell calls this every time the page becomes current.
    /// </summary>
    public Task LoadAsync(CancellationToken cancellationToken = default)
    {
        RefreshBeaconCommentPrecedence();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Describes which comment the active beacon mode will transmit, so the default
    /// field below is visibly a fallback rather than the effective value.
    /// </summary>
    private void RefreshBeaconCommentPrecedence()
    {
        if (_beaconService is null)
        {
            BeaconCommentPrecedence = string.Empty;
            return;
        }

        BeaconConfig active = _beaconService.CurrentConfiguration;
        string modeName = active.GetLocalizedDisplayName();

        BeaconCommentPrecedence = string.IsNullOrWhiteSpace(active.BeaconComment)
            ? Strings.Format("BeaconCommentUsedForActiveMode", modeName)
            : Strings.Format("BeaconCommentOverriddenByActiveMode", modeName, active.BeaconComment);
    }

    // Expose the current save task for tests to await completion
    internal Task CurrentSaveTask { get; private set; } = Task.CompletedTask;

    private void OnSymbolPickerPropertyChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        _logger?.LogDebug("SymbolPicker property changed: {PropertyName}", e.PropertyName);

        if (e.PropertyName == nameof(AprsSymbolPickerViewModel.TableCharacter))
        {
            _logger?.LogDebug("Syncing TableCharacter from SymbolPicker: {Value}", SymbolPicker.TableCharacter);
            SymbolTableCharacter = SymbolPicker.TableCharacter;
        }
        else if (e.PropertyName == nameof(AprsSymbolPickerViewModel.CodeCharacter))
        {
            _logger?.LogDebug("Syncing CodeCharacter from SymbolPicker: {Value}", SymbolPicker.CodeCharacter);
            SymbolCodeCharacter = SymbolPicker.CodeCharacter;
        }
        else if (e.PropertyName == nameof(AprsSymbolPickerViewModel.OverlayCharacter))
        {
            _logger?.LogDebug("Syncing OverlayCharacter from SymbolPicker: {Value}", SymbolPicker.OverlayCharacter);
            SymbolOverlayCharacter = SymbolPicker.OverlayCharacter;
        }
    }

    // Auto-save methods triggered by property changes
    partial void OnCallsignChanged(string value)
    {
        SetErrors(nameof(Callsign), ValidateCallsign(value));
        SaveSettings(
            settings => settings with { Aprs = settings.Aprs with { Callsign = value } },
            nameof(Callsign),
            debounce: true);
    }

    partial void OnSsidChanged(AprsSsid value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { Ssid = value } });
    }

    partial void OnSymbolTableCharacterChanged(string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            SaveSettings(settings => settings with { Aprs = settings.Aprs with { SymbolTable = value[0].ToSymbolTable() } });
        }
    }

    partial void OnSymbolCodeCharacterChanged(string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            SaveSettings(settings => settings with { Aprs = settings.Aprs with { SymbolCode = value[0].ToSymbolCode() } });
        }
    }

    partial void OnSymbolOverlayCharacterChanged(string? value)
    {
        SaveSettings(settings => settings with
        {
            Aprs = settings.Aprs with
            {
                SymbolOverlay = string.IsNullOrEmpty(value) ? null : value[0].ToSymbolCode(),
            },
        });
    }

    partial void OnDisplayTimeRangeChanged(Configuration.PacketDisplayTimeRange value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { DisplayTimeRange = value } });
    }

    partial void OnCustomDisplayTimeRangeHoursChanged(int value)
    {
        SetErrors(
            nameof(CustomDisplayTimeRangeHours),
            ValidateRange(
                value,
                SettingsValidation.MinCustomDisplayTimeRangeHours,
                SettingsValidation.MaxCustomDisplayTimeRangeHours,
                Strings.ValidationDisplayHoursRange));
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { CustomDisplayTimeRangeHours = value } }, nameof(CustomDisplayTimeRangeHours));
    }

    partial void OnPacketRetentionDaysChanged(int value)
    {
        SetErrors(
            nameof(PacketRetentionDays),
            ValidateRange(
                value,
                SettingsValidation.MinPacketRetentionDays,
                SettingsValidation.MaxPacketRetentionDays,
                Strings.ValidationRetentionDaysRange));
        SaveSettings(
            settings => settings with { Aprs = settings.Aprs with { PacketRetentionDays = value } },
            nameof(PacketRetentionDays));
    }

    partial void OnPacketRetentionMaxRowsChanged(int value)
    {
        SetErrors(
            nameof(PacketRetentionMaxRows),
            ValidateRange(
                value,
                SettingsValidation.MinPacketRetentionMaxRows,
                SettingsValidation.MaxPacketRetentionMaxRows,
                Strings.ValidationRetentionRowsRange));
        SaveSettings(
            settings => settings with { Aprs = settings.Aprs with { PacketRetentionMaxRows = value } },
            nameof(PacketRetentionMaxRows));
    }

    partial void OnLoadHistoryOnStartupChanged(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { LoadHistoryOnStartup = value } });
    }

    partial void OnPositionFormatChanged(PositionFormat value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { PositionFormat = value } });
    }

    partial void OnTileSourceChanged(Configuration.TileSourceType value)
    {
        SaveSettings(settings => settings with { Map = settings.Map with { TileSource = value } });
    }

    partial void OnMbTilesFilePathChanged(string? value)
    {
        SetErrors(nameof(MbTilesFilePath), ValidateMbTilesFilePath(value));
        OnPropertyChanged(nameof(MbTilesFilePathErrorMessage));
        SaveSettings(
            settings => settings with { Map = settings.Map with { MbTilesFilePath = value ?? string.Empty } },
            nameof(MbTilesFilePath),
            debounce: true);
    }

    partial void OnThemeChanged(Configuration.ThemeMode value)
    {
        // Apply immediately so the palette follows the operator's choice while the
        // save is still in flight; the persisted value is the source of truth on restart.
        _themeService?.Apply(value);
        SaveSettings(settings => settings with { Theme = value });
    }

    partial void OnEnableDigipeaterChanged(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { EnableDigipeater = value } });
    }

    partial void OnDigipeaterInsertCallsignChanged(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { DigipeaterInsertCallsign = value } });
    }

    partial void OnEnableAprsIsToRfGateChanged(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { EnableAprsIsToRfGate = value } });
    }

    partial void OnEnableRfToAprsIsGateChanged(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { EnableRfToAprsIsGate = value } });
    }

    partial void OnAprsIsToRfAllowlistChanged(string? value)
    {
        // An entry the policy cannot read would be dropped at runtime, silently
        // narrowing the gate. Reject it here so the saved allowlist always parses to
        // exactly what the operator sees.
        SetErrors(nameof(AprsIsToRfAllowlist), ValidateAprsIsToRfAllowlist(value));
        OnPropertyChanged(nameof(AprsIsToRfAllowlistErrorMessage));

        SaveSettings(
            settings => settings with
            {
                Aprs = settings.Aprs with
                {
                    AprsIsToRfAllowlist = string.IsNullOrWhiteSpace(value) ? null : value,
                },
            },
            nameof(AprsIsToRfAllowlist),
            debounce: true);
    }

    partial void OnMessageMaxRetriesChanged(int value)
    {
        SetErrors(
            nameof(MessageMaxRetries),
            ValidateRange(
                value,
                SettingsValidation.MinMessageMaxRetries,
                SettingsValidation.MaxMessageMaxRetries,
                Strings.ValidationMaxRetriesRange));
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { MessageMaxRetries = value } }, nameof(MessageMaxRetries));
    }

    partial void OnMessageRetryTimeoutSecondsChanged(int value)
    {
        SetErrors(
            nameof(MessageRetryTimeoutSeconds),
            ValidateRange(
                value,
                SettingsValidation.MinMessageRetryTimeoutSeconds,
                SettingsValidation.MaxMessageRetryTimeoutSeconds,
                Strings.ValidationRetryTimeoutRange));
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { MessageRetryTimeoutSeconds = value } }, nameof(MessageRetryTimeoutSeconds));
    }

    partial void OnMessageExpiryMinutesChanged(int value)
    {
        SetErrors(
            nameof(MessageExpiryMinutes),
            ValidateRange(
                value,
                SettingsValidation.MinMessageExpiryMinutes,
                SettingsValidation.MaxMessageExpiryMinutes,
                Strings.ValidationExpiryMinutesRange));
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { MessageExpiryMinutes = value } }, nameof(MessageExpiryMinutes));
    }

    partial void OnShowMessageTextInNotificationsChanged(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { ShowMessageTextInNotifications = value } });
    }

    partial void OnAutoAcknowledgeMessagesChanged(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { AutoAcknowledgeMessages = value } });
    }

    partial void OnBeaconCommentChanged(string? value)
    {
        SetErrors(nameof(BeaconComment), ValidateBeaconComment(value));
        OnPropertyChanged(nameof(BeaconCommentErrorMessage));
        SaveSettings(
            settings => settings with { Aprs = settings.Aprs with { BeaconComment = value } },
            nameof(BeaconComment),
            debounce: true);
    }

    partial void OnDigipeaterPathChanged(string? value)
    {
        SetErrors(nameof(DigipeaterPath), ValidateDigipeaterPath(value));
        OnPropertyChanged(nameof(DigipeaterPathErrorMessage));
        SaveSettings(
            settings => settings with { Aprs = settings.Aprs with { DigipeaterPath = value } },
            nameof(DigipeaterPath),
            debounce: true);
    }

    private static readonly AprsPathAttribute DigipeaterPathRule = new();

    private static readonly AprsAllowlistAttribute AprsIsToRfAllowlistRule = new();

    private static IReadOnlyList<string> ValidateCallsign(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [Strings.ValidationCallsignRequired];
        }

        // The rule is SettingsValidation's, so the page cannot accept a callsign the
        // settings document would reject when the value is saved.
        return SettingsValidation.IsValidCallsign(value)
            ? []
            : [Strings.ValidationCallsignFormat];
    }

    private static IReadOnlyList<string> ValidateRange(
        int value,
        int minimum,
        int maximum,
        string message)
    {
        return value >= minimum && value <= maximum ? [] : [message];
    }

    private static IReadOnlyList<string> ValidateBeaconComment(string? value)
    {
        return value is null || value.Length <= SettingsValidation.MaxBeaconCommentLength
            ? []
            : [Strings.ValidationCommentMaxLength];
    }

    private static IReadOnlyList<string> ValidateMbTilesFilePath(string? value)
    {
        try
        {
            _ = SettingsValidation.MbTilesFilePath(value);
            return [];
        }
        catch (ArgumentException)
        {
            return [Strings.ValidationMapFilePath];
        }
    }

    private static IReadOnlyList<string> ValidateDigipeaterPath(string? value)
    {
        return DigipeaterPathRule.IsValid(value)
            ? []
            : [Strings.ValidationDigipeaterPathFormat];
    }

    private static IReadOnlyList<string> ValidateAprsIsToRfAllowlist(string? value)
    {
        return AprsIsToRfAllowlistRule.IsValid(value)
            ? []
            : [Strings.ValidationAprsIsToRfAllowlistFormat];
    }

    partial void OnDigipeaterRespondToWide1Changed(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { DigipeaterRespondToWide1 = value } });
    }

    partial void OnDigipeaterRespondToWide2Changed(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { DigipeaterRespondToWide2 = value } });
    }

    partial void OnDigipeaterRespondToTraceChanged(bool value)
    {
        SaveSettings(settings => settings with { Aprs = settings.Aprs with { DigipeaterRespondToTrace = value } });
    }

    private void SaveSettings(
        Func<Configuration.Settings.AppSettings, Configuration.Settings.AppSettings> update,
        string? validatedProperty = null,
        bool debounce = false)
    {
        if (_isInitializing || _disposed ||
            (validatedProperty is not null && GetErrors(validatedProperty).Cast<string>().Any()))
        {
            return;
        }

        if (!debounce)
        {
            CurrentSaveTask = SaveAfterAsync(CurrentSaveTask, update);
            return;
        }

        // A keystroke supersedes the save it interrupted: each update carries the
        // whole edited value, so only the newest one has to reach the file.
        _pendingTextSave?.Cancel();
        _pendingTextSave?.Dispose();
        CancellationTokenSource pending = new();
        _pendingTextSave = pending;
        CurrentSaveTask = SaveAfterDelayAsync(CurrentSaveTask, update, pending.Token);
    }

    private async Task SaveAfterDelayAsync(
        Task previousSave,
        Func<Configuration.Settings.AppSettings, Configuration.Settings.AppSettings> update,
        CancellationToken cancellationToken)
    {
        try
        {
            await previousSave.ConfigureAwait(true);
            await Task.Delay(_textSaveDelay, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await SaveAfterAsync(Task.CompletedTask, update).ConfigureAwait(true);
    }

    private async Task SaveAfterAsync(
        Task previousSave,
        Func<Configuration.Settings.AppSettings, Configuration.Settings.AppSettings> update)
    {
        try
        {
            await previousSave.ConfigureAwait(true);
            await _configurationService.UpdateAsync(update).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A save raced the page closing or a newer edit. The newer edit carries
            // the whole value, so this one has nothing left to write.
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error saving settings");
        }
    }

    [RelayCommand]
    private void OpenBeaconingSettings() => _navigationService.NavigateTo<DynamicBeaconingViewModel>();

    [RelayCommand]
    private void OpenDownloadOfflineMap() => _navigationService.NavigateTo<DownloadOfflineMapViewModel>();

    [RelayCommand]
    private void OpenSupport() => _navigationService.NavigateTo<SupportViewModel>();

    [RelayCommand]
    private void OpenMessageTemplates() => _navigationService.NavigateTo<MessageTemplatesViewModel>();

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _pendingTextSave?.Cancel();
        _pendingTextSave?.Dispose();
        _pendingTextSave = null;

        SymbolPicker?.PropertyChanged -= OnSymbolPickerPropertyChanged;
    }
}
