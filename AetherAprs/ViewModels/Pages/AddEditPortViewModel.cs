// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Helpers;
using AetherAprs.Localization;
using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Bluetooth;
using AetherAprs.Services.Ports;
using AetherAprs.Services.UI;
using AetherAprs.Transports.Kiss;
using AetherAprs.ViewModels.Components;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

namespace AetherAprs.ViewModels.Pages;

public partial class AddEditPortViewModel : ViewModelBase, IDisposable
{
    private readonly INavigationService _navigationService;
    private readonly IPortService _portService;
    private readonly IRuntimePortTelemetry _portTelemetry;
    private readonly IKissStreamFactory _kissStreamFactory;
    private readonly IBluetoothLeScanner _bleScanner;
    private readonly IBluetoothClassicDeviceProvider _classicDeviceProvider;
    private readonly IAudioDeviceCatalog? _audioDeviceCatalog;
    private readonly ILogger<AddEditPortViewModel>? _logger;
    private readonly ITransientFeedbackService? _transientFeedbackService;
    private readonly IUiDispatcher? _uiDispatcher;
    private CancellationTokenSource? _bleScanCts;
    private PortConfig? _existingConfig;
    private bool _isNameManuallyEdited;
    private int _portNumber;
    private Guid? _editingPortId;
    private KissTransportKind? _fallbackTransportKind;
    private readonly ObservableCollection<KissTransportKind> _availableKissTransportKinds = [];
    private IKissTransportSettings? _storedTransport;
    private KissTransportKind? _storedTransportKind;

    /// <summary>
    /// The FX.25 preference stored for the port being edited, if any. The editor has no
    /// control for it yet (T-042 and later), so saving the rest of the form must keep the
    /// stored value rather than rebuild the settings without it and silently turn a
    /// deliberate opt-in back off (ADR-0014).
    /// </summary>
    private Fx25Settings? _storedFx25;

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAprsIsSectionVisible))]
    [NotifyPropertyChangedFor(nameof(IsKissSectionVisible))]
    [NotifyPropertyChangedFor(nameof(IsAfskSectionVisible))]
    [NotifyPropertyChangedFor(nameof(IsIcomSectionVisible))]
    public partial PortType SelectedPortSettingsType { get; set; } = PortType.AprsIs;

    [ObservableProperty]
    public partial string Server { get; set; } = AprsIsSettings.DefaultServer;

    [ObservableProperty]
    public partial int ServerPort { get; set; } = AprsIsSettings.DefaultServerPort;

    [ObservableProperty]
    public partial string Passcode { get; set; } = AprsIsSettings.DefaultPasscode;

    /// <summary>
    /// Visual APRS-IS filter builder. Replaces the free-text filter field.
    /// </summary>
    public AprsIsFilterBuilderViewModel FilterBuilder { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTcpSectionVisible))]
    [NotifyPropertyChangedFor(nameof(IsBluetoothLeSectionVisible))]
    [NotifyPropertyChangedFor(nameof(IsBluetoothClassicSectionVisible))]
    public partial KissTransportKind SelectedKissTransportKind { get; set; } = KissTransportKind.Tcp;

    [ObservableProperty]
    public partial string TcpHost { get; set; } = TcpKissTransportSettings.DefaultHost;

    [ObservableProperty]
    public partial int TcpPort { get; set; } = TcpKissTransportSettings.DefaultPort;

    /// <summary>
    /// How the AFSK modem keys the transmitter. Only the modes the platform can
    /// actually perform are offered; see <see cref="SupportsPhysicalPtt"/>.
    /// </summary>
    [ObservableProperty]
    public partial PttMode SelectedPttMode { get; set; } = SoundcardSettings.DefaultPttMode;

    [ObservableProperty]
    public partial int AfskTxDelayMs { get; set; } = SoundcardSettings.DefaultTxDelayMs;

    [ObservableProperty]
    public partial int AfskTxTailMs { get; set; } = SoundcardSettings.DefaultTxTailMs;

    [ObservableProperty]
    public partial int AfskSlotTimeMs { get; set; } = SoundcardSettings.DefaultSlotTimeMs;

    [ObservableProperty]
    public partial int AfskPersist { get; set; } = SoundcardSettings.DefaultPersist;

    /// <summary>
    /// The modem mode the port decodes and transmits (ADR-0007). The selector offers the
    /// modes this platform supports; the tuning indicator section appears only for HF, where
    /// the discriminator's hertz-scale output makes it meaningful (ADR-0016).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHfModeSelected))]
    [NotifyPropertyChangedFor(nameof(ModeWidebandNote))]
    public partial ModemMode SelectedMode { get; set; } = SoundcardSettings.DefaultMode;

    /// <summary>
    /// The operator's manual tuning shift for this port (ADR-0004, ADR-0015). One value
    /// moves both tones on receive and transmit; the statistics report the residual after it.
    /// </summary>
    [ObservableProperty]
    public partial double AfskTuneOffsetHz { get; set; } = SoundcardSettings.DefaultTuneOffset.Value;

    [ObservableProperty]
    public partial BluetoothLeAdvertisement? SelectedBleDevice { get; set; }

    [ObservableProperty]
    public partial BluetoothClassicDevice? SelectedSppDevice { get; set; }

    [ObservableProperty]
    public partial bool IsBleScanning { get; set; }

    [ObservableProperty]
    public partial string BleStatusText { get; set; } = string.Empty;

    /// <summary>
    /// Message shown next to the save action when the port could not be saved.
    /// Kept separate from the Bluetooth scan status so a storage failure never
    /// looks like a scanning problem.
    /// </summary>
    [ObservableProperty]
    public partial string SaveErrorText { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the stored APRS-IS passcode could
    /// not be read from the platform secret store. The port still loads, but it is
    /// receive-only until the operator enters the passcode again here.
    /// </summary>
    [ObservableProperty]
    public partial bool HasUnavailableCredentials { get; set; }

    [ObservableProperty]
    public partial string SppStatusText { get; set; } = string.Empty;

    /// <summary>
    /// The stage the port's last connection attempt reached, so a failed connect
    /// names what stopped (device lookup, GATT discovery, payload negotiation)
    /// instead of showing nothing at all.
    /// </summary>
    [ObservableProperty]
    public partial string ConnectionStatusText { get; set; } = string.Empty;

    /// <summary>
    /// What the attempt negotiated: usable payload, write mode, notification state
    /// and the attempt number.
    /// </summary>
    [ObservableProperty]
    public partial string ConnectionDetailText { get; set; } = string.Empty;

    /// <summary>
    /// Stated warning when the configured transport has no connector on this
    /// platform, so an unavailable route is visible instead of silently swapped for
    /// another one.
    /// </summary>
    [ObservableProperty]
    public partial string UnavailableTransportText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsRx { get; set; } = true;

    [ObservableProperty]
    public partial bool IsTx { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowOnMap { get; set; } = true;

    [ObservableProperty]
    public partial bool AllowDigipeat { get; set; } = true;

    public ObservableCollection<BluetoothLeAdvertisement> BleDevices { get; } = [];

    public ObservableCollection<BluetoothClassicDevice> SppDevices { get; } = [];

    public bool IsEditing => _existingConfig is not null;

    public string Title => IsEditing
        ? (string.IsNullOrEmpty(Name) ? Strings.Get("EditPort") : Strings.Format("EditPortNamed", Name))
        : Strings.Get("AddPort");

    public PortType[] PortTypes { get; } = [PortType.AprsIs, PortType.Kiss, PortType.Afsk, PortType.Icom];

    /// <summary>Whether the APRS-IS form section applies to the selected type.</summary>
    public bool IsAprsIsSectionVisible => SelectedPortSettingsType is PortType.AprsIs;

    /// <summary>Whether the KISS form section applies to the selected type.</summary>
    public bool IsKissSectionVisible => SelectedPortSettingsType is PortType.Kiss;

    /// <summary>Whether the AFSK form section applies to the selected type.</summary>
    public bool IsAfskSectionVisible => SelectedPortSettingsType is PortType.Afsk;

    /// <summary>Whether the Icom form section applies to the selected type.</summary>
    public bool IsIcomSectionVisible => SelectedPortSettingsType is PortType.Icom;

    /// <summary>
    /// Whether the tunable HF mode is selected, which is when the tuning indicator is shown:
    /// the discriminator's soft value is in hertz, so the crosshair is meaningful there and
    /// only there (ADR-0016).
    /// </summary>
    public bool IsHfModeSelected => SelectedPortSettingsType is PortType.Afsk
        && SelectedMode is ModemMode.Hf300;

    /// <summary>
    /// The wideband caveat shown beside the mode selector when a baseband mode is chosen. The app
    /// cannot check the analogue path (ADR-0019), so it states the requirement plainly and leaves
    /// the verdict to the operator and the statistics. Empty for the narrow modes.
    /// </summary>
    public string ModeWidebandNote => SelectedPortSettingsType is PortType.Afsk
        && ModemProfiles.For(SelectedMode).Deviation.Value > 0.0
            ? Strings.Get("ModeNeedsWidebandAudio")
            : string.Empty;

    /// <summary>
    /// Modem modes the editor offers. All three software modes: the two AFSK modes and the G3RUH
    /// baseband mode the demodulator now decodes. A G3RUH port is refused on a device whose sample
    /// rate is below the mode's floor (ADR-0017), and the note beside it states the wideband
    /// requirement the app cannot check (ADR-0019).
    /// </summary>
    public ModemMode[] AvailableModes { get; } = [ModemMode.Bell202_1200, ModemMode.Hf300, ModemMode.G3Ruh_9600];

    /// <summary>
    /// The live tuning indicator for this port, or <see langword="null"/> when the port has
    /// never been saved. It is created lazily from the port id the first time the editor
    /// shows it for an existing HF port.
    /// </summary>
    [ObservableProperty]
    public partial TuningIndicatorViewModel? TuningIndicator { get; private set; }

    /// <summary>Whether the TCP form section applies to the selected transport.</summary>
    public bool IsTcpSectionVisible => SelectedKissTransportKind is KissTransportKind.Tcp;

    /// <summary>Whether the Bluetooth LE form section applies to the selected transport.</summary>
    public bool IsBluetoothLeSectionVisible => SelectedKissTransportKind is KissTransportKind.BluetoothLe;

    /// <summary>Whether the Bluetooth Classic form section applies to the selected transport.</summary>
    public bool IsBluetoothClassicSectionVisible => SelectedKissTransportKind is KissTransportKind.BluetoothClassicSpp;

    /// <summary>
    /// Transmitter keying modes the operator can choose. A platform whose PTT keyer
    /// factory cannot key a transmitter only offers <see cref="PttMode.Vox"/>, because
    /// promising speaker-mic keying there would be a setting that cannot work.
    /// </summary>
    public ObservableCollection<PttMode> AvailablePttModes { get; } = [];

    /// <summary>
    /// Whether this platform can key a physical PTT control at all, read from the
    /// per-port keyer factory (ADR-0012).
    /// </summary>
    public bool SupportsPhysicalPtt { get; }

    /// <summary>
    /// Stated warning shown when this platform cannot key a physical PTT, so the
    /// single VOX choice is explained instead of looking like a missing option.
    /// </summary>
    public string PttModeUnavailableText => SupportsPhysicalPtt
        ? string.Empty
        : Strings.Get("PttModeUnavailable");

    /// <summary>
    /// Transports the editor offers. The supported transports come first; a stored
    /// port that names a transport this platform cannot open keeps that entry so the
    /// configuration is shown as it was saved instead of being rewritten.
    /// </summary>
    public IReadOnlyList<KissTransportKind> AvailableKissTransportKinds => _availableKissTransportKinds;

    /// <summary>
    /// Whether the platform's connector set is known. A host that registers no
    /// connector at all (the design-time host) cannot distinguish "this platform does
    /// not support Bluetooth" from "nothing is wired up here", so it must not label
    /// every transport unavailable.
    /// </summary>
    private bool CanDetectUnavailableTransports => _fallbackTransportKind is null;

    public AddEditPortViewModel(
        INavigationService navigationService,
        IPortService portService,
        IRuntimePortTelemetry portTelemetry,
        IKissStreamFactory kissStreamFactory,
        IBluetoothLeScanner bleScanner,
        IBluetoothClassicDeviceProvider classicDeviceProvider,
        AprsIsFilterBuilderViewModel filterBuilder,
        ILogger<AddEditPortViewModel>? logger = null,
        ITransientFeedbackService? transientFeedbackService = null,
        IUiDispatcher? uiDispatcher = null,
        IPttKeyerFactory? pttKeyerFactory = null,
        IAudioDeviceCatalog? audioDeviceCatalog = null)
    {
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _portService = portService ?? throw new ArgumentNullException(nameof(portService));
        _portTelemetry = portTelemetry ?? throw new ArgumentNullException(nameof(portTelemetry));
        _kissStreamFactory = kissStreamFactory ?? throw new ArgumentNullException(nameof(kissStreamFactory));
        _bleScanner = bleScanner ?? throw new ArgumentNullException(nameof(bleScanner));
        _classicDeviceProvider = classicDeviceProvider ?? throw new ArgumentNullException(nameof(classicDeviceProvider));
        FilterBuilder = filterBuilder ?? throw new ArgumentNullException(nameof(filterBuilder));
        _audioDeviceCatalog = audioDeviceCatalog;
        _logger = logger;
        _transientFeedbackService = transientFeedbackService;
        _uiDispatcher = uiDispatcher;
        SupportsPhysicalPtt = pttKeyerFactory?.CanKeyTransmitter ?? false;
        AvailablePttModes.Add(PttMode.Vox);
        if (SupportsPhysicalPtt)
        {
            AvailablePttModes.Add(PttMode.SpeakerMic);
        }
        // Connection stages come from the runtime telemetry service, which exists
        // whether or not a transport is plugged in: the editor never has to fall back
        // to a null implementation.
        _portTelemetry.ConnectionProgress += OnConnectionProgress;

        IReadOnlyCollection<Type> supported = _kissStreamFactory.SupportedTransports;
        foreach (Type transportType in supported)
        {
            _availableKissTransportKinds.Add(KissTransportKindResolver.FromSettingsType(transportType));
        }

        if (_availableKissTransportKinds.Count == 0)
        {
            // No connector is registered (the desktop test host), so the editor still
            // has to offer one valid route rather than an empty list. The fallback is
            // the only transport in the list, and it is presented as usable because
            // nothing else can be chosen.
            _fallbackTransportKind = KissTransportKind.Tcp;
            _availableKissTransportKinds.Add(KissTransportKind.Tcp);
        }

        SelectedKissTransportKind = _availableKissTransportKinds.Contains(KissTransportKind.Tcp)
            ? KissTransportKind.Tcp
            : _availableKissTransportKinds[0];

        Name = string.Empty;
        Passcode = AprsIsSettings.DefaultPasscode;
    }

    public void Initialize(string globalCallsign, int nextPortNumber, PortConfig? existingConfig = null)
    {
        _existingConfig = existingConfig;
        _portNumber = nextPortNumber;
        _editingPortId = existingConfig?.Id;
        _storedFx25 = null;
        OnPropertyChanged(nameof(IsEditing));
        UpdateUnavailableTransportText();

        if (existingConfig != null)
        {
            PopulateFrom(existingConfig);
            _isNameManuallyEdited = true; // Existing ports have user-defined names
            ShowStoredConnectionProgress(existingConfig.Id);
        }
        else
        {
            _isNameManuallyEdited = false;
            Name = GenerateDefaultPortName();
            Passcode = AprsPasscode.Compute(globalCallsign);
        }

        OnPropertyChanged(nameof(Title));
    }

    private string GenerateDefaultPortName()
    {
        string key = PortTypeDisplayName.DefaultNameTemplate(SelectedPortSettingsType);
        return Strings.Format(key, _portNumber);
    }

    /// <summary>
    /// Shows the stage and the negotiated detail of the port's last connection, so
    /// the editor explains a port that is enabled but not connected.
    /// </summary>
    /// <param name="portId">Port being edited.</param>
    internal void ShowStoredConnectionProgress(Guid portId)
    {
        ApplyConnectionProgress(_portTelemetry.GetConnectionProgress(portId));
    }

    /// <summary>
    /// Reports the terminal stage of a connection attempt made from this page.
    /// </summary>
    /// <param name="portId">Port the attempt belonged to.</param>
    /// <param name="progress">Report to show.</param>
    internal void ApplyConnectionProgress(Guid portId, KissConnectionProgress? progress)
    {
        if (_editingPortId != portId)
        {
            return;
        }

        ApplyConnectionProgress(progress);
    }

    private void ApplyConnectionProgress(KissConnectionProgress? progress)
    {
        if (progress is null)
        {
            ConnectionStatusText = string.Empty;
            ConnectionDetailText = string.Empty;
            return;
        }

        ConnectionStatusText = KissConnectionStatusText.DescribeStage(progress);
        ConnectionDetailText = KissConnectionStatusText.DescribeDetail(progress);
    }

    private void OnConnectionProgress(object? sender, PortConnectionProgressEventArgs args)
    {
        if (_uiDispatcher is null)
        {
            ApplyConnectionProgress(args.PortId, args.Progress);
        }
        else
        {
            _uiDispatcher.Post(() => ApplyConnectionProgress(args.PortId, args.Progress));
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        StopBleScan();
        _navigationService.GoBack();
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsSaving)
        {
            return;
        }

        IsSaving = true;
        SaveErrorText = string.Empty;
        try
        {
            StopBleScan();

            if (!TryValidate(out string validationError))
            {
                SaveErrorText = validationError;
                return;
            }

            // The save resumes on the thread that started it: what follows navigates
            // back and resets IsSaving and the save command, and a view's button
            // refuses to read Command from any other thread, which aborted the app
            // after the port had already been written.
            if (_existingConfig != null)
            {
                // Only the fields this form owns are sent. Enablement belongs to the
                // port card's toggle, so a save cannot revert a change made while the
                // form was open.
                await _portService.UpdatePortAsync(_existingConfig.Id, BuildSettings()).ConfigureAwait(true);
            }
            else
            {
                // A port the operator just created is enabled by default: saving the
                // form is the request to run it, so it must connect immediately
                // instead of waiting for a second visit to toggle it on.
                PortConfig added = BuildSettings().ApplyTo(new PortConfig());
                added.IsEnabled = true;
                await _portService.AddPortAsync(added).ConfigureAwait(true);
            }

            _navigationService.GoBack();
            _transientFeedbackService?.Show(Strings.Get("PortSavedFeedback"));
        }
        catch (Exception ex)
        {
            // Surface the failure instead of silently swallowing it; the user
            // stays on the form and the button remains usable for a retry. The
            // text belongs to the save action, not to the Bluetooth scan status,
            // and it names the category rather than echoing the provider message.
            SaveErrorText = Strings.Format("ErrorPrefix", UserFacingFailure.Describe(ex));
            _logger?.LogError(ex, "Failed to save port configuration");
        }
        finally
        {
            IsSaving = false;
            SaveCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanSave() => !IsSaving;

    [RelayCommand]
    private async Task StartBleScanAsync()
    {
        if (IsBleScanning)
        {
            return;
        }

        BleStatusText = string.Empty;
        BleDevices.Clear();
        SelectedBleDevice = null;

        // A scan that is still unwinding is cancelled before its source is replaced;
        // the loop that owns the source disposes it in its own finally, so nothing
        // disposes a token another loop may still be waiting on.
        CancellationTokenSource? superseded = _bleScanCts;
        superseded?.Cancel();

        CancellationTokenSource scanCts = new();
        _bleScanCts = scanCts;
        CancellationToken token = scanCts.Token;
        IsBleScanning = true;

        try
        {
            await foreach (BluetoothLeAdvertisement? advertisement in _bleScanner.ScanAsync(token).ConfigureAwait(true))
            {
                BluetoothLeAdvertisement? existing = BleDevices.FirstOrDefault(device =>
                    string.Equals(device.Address, advertisement.Address, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    // Keep the existing item instance. Android reports the same
                    // peripheral repeatedly with changing RSSI; replacing the
                    // collection item for every advertisement resets the open
                    // ListBox's selection and scroll position.
                    continue;
                }
                else
                {
                    BleDevices.Add(advertisement);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when the user stops scanning or navigates away.
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Bluetooth LE scan failed");
            BleStatusText = UserFacingFailure.Describe(ex);
        }
        finally
        {
            IsBleScanning = false;

            if (ReferenceEquals(_bleScanCts, scanCts))
            {
                _bleScanCts = null;
            }

            scanCts.Dispose();
        }
    }

    [RelayCommand]
    private void StopBleScan()
    {
        // The loop disposes its own source; releasing the field here stops a later
        // start from cancelling a source this command already let go of.
        CancellationTokenSource? cts = _bleScanCts;
        _bleScanCts = null;
        cts?.Cancel();
        IsBleScanning = false;
    }

    [RelayCommand]
    private async Task RefreshSppDevicesAsync()
    {
        SppStatusText = string.Empty;

        try
        {
            // GetBondedDevicesAsync ensures the Bluetooth permission itself, so the
            // prompt belongs to the layer that needs it rather than this one.
            IReadOnlyList<BluetoothClassicDevice> devices = await _classicDeviceProvider.GetBondedDevicesAsync().ConfigureAwait(true);
            string? selectedAddress = SelectedSppDevice?.Address;

            SppDevices.Clear();
            foreach (BluetoothClassicDevice device in devices)
            {
                SppDevices.Add(device);
            }

            SelectedSppDevice = selectedAddress is null
                ? null
                : SppDevices.FirstOrDefault(device =>
                    string.Equals(device.Address, selectedAddress, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Bluetooth Classic device refresh failed");
            SppStatusText = UserFacingFailure.Describe(ex);
        }
    }

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(Title));

        // Track if user manually edited the name (unless we're initializing)
        if (_portNumber > 0 && !string.IsNullOrEmpty(value))
        {
            string expectedDefault = GenerateDefaultPortName();
            if (value != expectedDefault)
            {
                _isNameManuallyEdited = true;
            }
        }
    }

    partial void OnSelectedKissTransportKindChanged(KissTransportKind value)
    {
        if (value is not KissTransportKind.BluetoothLe)
        {
            StopBleScan();
        }

        UpdateUnavailableTransportText();
    }

    /// <summary>
    /// States when the selected transport has no connector on this platform, so an
    /// unsupported route is visibly unavailable rather than looking like a working
    /// one that merely fails to connect.
    /// </summary>
    private void UpdateUnavailableTransportText()
    {
        if (!CanDetectUnavailableTransports
            || SelectedKissTransportKind == _fallbackTransportKind
            || SelectedKissTransportKind is KissTransportKind.Unknown)
        {
            // A port with no transport configured has no route to declare
            // unavailable, and the fallback is the only route on a host with no
            // connectors, so it is presented as usable.
            UnavailableTransportText = string.Empty;
            return;
        }

        UnavailableTransportText =
            _kissStreamFactory.IsTransportSupported(KissTransportKindResolver.SettingsType(SelectedKissTransportKind))
                ? string.Empty
                : KissConnectionStatusText.DescribeUnavailableTransport(SelectedKissTransportKind);
    }

    partial void OnSelectedPortSettingsTypeChanged(PortType value)
    {
        if (value != PortType.Kiss)
        {
            StopBleScan();
        }

        OnPropertyChanged(nameof(ModeWidebandNote));

        // Auto-update port name when type changes, but only if user hasn't manually edited it
        if (!_isNameManuallyEdited && _portNumber > 0)
        {
            Name = GenerateDefaultPortName();
        }
    }

    internal void PopulateFrom(PortConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        Name = config.Name;
        SelectedPortSettingsType = config.TypeSettings?.Type ?? PortType.AprsIs;
        IsRx = config.IsRx;
        IsTx = config.IsTx;
        ShowOnMap = config.ShowOnMap;
        AllowDigipeat = config.AllowDigipeat;

        if (config.TypeSettings is AprsIsSettings aprsIs)
        {
            Server = aprsIs.Server;
            ServerPort = aprsIs.ServerPort;

            // A passcode that could not be decrypted is not the operator's secret
            // and must not be shown as if it were; leave the field empty so the
            // re-entry is an explicit action rather than an invisible overwrite.
            HasUnavailableCredentials = config.CredentialsUnavailable;
            Passcode = config.CredentialsUnavailable ? string.Empty : aprsIs.Passcode;
            FilterBuilder.Load(aprsIs.Filter);
        }

        if (config.TypeSettings is KissSettings kiss)
        {
            KissTransportKind transportKind = KissTransportKindResolver.FromSettings(kiss.Transport);
            if (transportKind is not KissTransportKind.Unknown && AvailableKissTransportKinds.Contains(transportKind))
            {
                SelectedKissTransportKind = transportKind;
            }
            else if (transportKind is not KissTransportKind.Unknown && CanDetectUnavailableTransports)
            {
                // The stored transport has no connector on this platform. Keep it in
                // the list so the saved configuration is shown as it is and stays
                // visibly unavailable, instead of being silently replaced by whichever
                // transport happened to be selected.
                _storedTransportKind = transportKind;
                _storedTransport = kiss.Transport;
                _availableKissTransportKinds.Add(transportKind);
                SelectedKissTransportKind = transportKind;
            }

            switch (kiss.Transport)
            {
                case TcpKissTransportSettings tcp:
                    TcpHost = tcp.Host;
                    TcpPort = tcp.Port;
                    break;

                case BluetoothLeKissTransportSettings ble:
                    BluetoothLeAdvertisement bleDevice = new(
                        ble.DeviceAddress,
                        ble.DeviceName,
                        0,
                        [ble.ServiceUuid]);
                    BleDevices.Clear();
                    if (!string.IsNullOrWhiteSpace(ble.DeviceAddress))
                    {
                        BleDevices.Add(bleDevice);
                        SelectedBleDevice = bleDevice;
                    }
                    break;

                case BluetoothClassicKissTransportSettings spp:
                    BluetoothClassicDevice sppDevice = new(spp.DeviceAddress, spp.DeviceName);
                    SppDevices.Clear();
                    if (!string.IsNullOrWhiteSpace(spp.DeviceAddress))
                    {
                        SppDevices.Add(sppDevice);
                        SelectedSppDevice = sppDevice;
                    }
                    break;
            }
        }

        if (config.TypeSettings is SoundcardSettings afsk)
        {
            SelectedPttMode = afsk.PttMode;
            if (!AvailablePttModes.Contains(afsk.PttMode))
            {
                // The stored mode cannot be performed here (no physical PTT on this
                // platform). Keep it selectable so the saved configuration is shown as
                // it is and round-trips on save, instead of being silently rewritten.
                AvailablePttModes.Add(afsk.PttMode);
            }

            AfskTxDelayMs = afsk.TxDelayMs;
            AfskTxTailMs = afsk.TxTailMs;
            AfskSlotTimeMs = afsk.SlotTimeMs;
            AfskPersist = afsk.Persist;
            SelectedMode = afsk.Mode;
            AfskTuneOffsetHz = afsk.TuneOffset.Value;
            _storedFx25 = afsk.Fx25;
            TuningIndicator = _editingPortId is { } portId
                ? new TuningIndicatorViewModel(_portTelemetry, portId)
                : null;
        }
    }

    /// <summary>
    /// Checks the editable fields in context before anything is persisted, so an
    /// invalid edit is reported with a localized message instead of a raw
    /// configuration exception, and the stored port keeps working unchanged.
    /// </summary>
    private bool TryValidate(out string error)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            error = Strings.Get("ValidationPortNameRequired");
            return false;
        }

        if (Name.Length > PortConfig.MaxNameLength)
        {
            error = Strings.Format("ValidationPortNameTooLong", PortConfig.MaxNameLength);
            return false;
        }

        if (SelectedPortSettingsType is PortType.AprsIs)
        {
            return TryValidateAprsIs(out error);
        }

        if (SelectedPortSettingsType is PortType.Kiss)
        {
            return TryValidateKiss(out error);
        }

        if (SelectedPortSettingsType is PortType.Afsk)
        {
            return TryValidateAfsk(out error);
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Rejects an AFSK edit the settings type would refuse, so the operator sees the
    /// offending field instead of a raw argument exception after pressing save.
    /// </summary>
    private bool TryValidateAfsk(out string error)
    {
        error = string.Empty;

        if (!Enum.IsDefined(SelectedPttMode))
        {
            error = Strings.Get("ValidationPttModeRequired");
            return false;
        }

        // The one hard gate the app applies (ADR-0017, ADR-0019): a mode whose sample-rate floor
        // the device cannot meet is refused, and the message names both rates instead of silently
        // reverting the operator's mode choice.
        MinimumSampleRateGate.Result rate = MinimumSampleRateGate.Evaluate(
            ModemProfiles.For(SelectedMode),
            ResolveDeviceSampleRate());

        if (rate is MinimumSampleRateGate.Result.TooLow tooLow)
        {
            error = Strings.Format(
                "ValidationModeSampleRateTooLow",
                tooLow.Required.Value,
                tooLow.Reported.Value);
            return false;
        }

        if (AfskTxDelayMs < 0)
        {
            error = Strings.Get("ValidationTxDelayRange");
            return false;
        }

        if (AfskTxTailMs < 0)
        {
            error = Strings.Get("ValidationTxTailRange");
            return false;
        }

        if (AfskSlotTimeMs < 0)
        {
            error = Strings.Get("ValidationSlotTimeRange");
            return false;
        }

        if (AfskPersist is < 0 or > 255)
        {
            error = Strings.Get("ValidationPersistRange");
            return false;
        }

        return true;
    }

    /// <summary>
    /// The sample rate the selected capture device reports, or the CD-audio rate when the catalog
    /// exposes no device (the design-time host or a platform that lists none). The minimum-rate
    /// gate is evaluated against this reported rate (ADR-0017).
    /// </summary>
    private SampleRate ResolveDeviceSampleRate()
    {
        if (_audioDeviceCatalog is null)
        {
            return SampleRate.CdAudio;
        }

        IReadOnlyList<AudioDeviceDescriptor> captures =
            _audioDeviceCatalog.GetDevices(AudioDeviceDirection.Input);

        AudioDeviceDescriptor? device = null;
        foreach (AudioDeviceDescriptor candidate in captures)
        {
            if (candidate.IsDefault)
            {
                device = candidate;
                break;
            }
        }

        device ??= captures.Count > 0 ? captures[0] : null;

        return device?.NativeSampleRate ?? SampleRate.CdAudio;
    }

    private bool TryValidateAprsIs(out string error)
    {
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(Server))
        {
            error = Strings.Get("ValidationServerRequired");
            return false;
        }

        if (Server.Length > AprsIsSettings.MaxServerLength)
        {
            error = Strings.Format("ValidationServerTooLong", AprsIsSettings.MaxServerLength);
            return false;
        }

        if (ServerPort is < 1 or > 65535)
        {
            error = Strings.Format("ValidationPortRange", 1, 65535);
            return false;
        }

        // A credentials failure that the operator has not re-entered keeps the port
        // receive-only, which BuildConfig persists as the anonymous passcode; that is
        // a deliberate choice, not an invalid edit.
        bool credentialsMissing = HasUnavailableCredentials && string.IsNullOrWhiteSpace(Passcode);
        if (!credentialsMissing && string.IsNullOrWhiteSpace(Passcode))
        {
            error = Strings.Get("ValidationPasscodeRequired");
            return false;
        }

        if (Passcode.Length > AprsIsSettings.MaxPasscodeLength)
        {
            error = Strings.Format("ValidationPasscodeTooLong", AprsIsSettings.MaxPasscodeLength);
            return false;
        }

        if (FilterBuilder.Filter.Length > AprsIsSettings.MaxFilterLength)
        {
            error = Strings.Format("ValidationFilterTooLong", AprsIsSettings.MaxFilterLength);
            return false;
        }

        return true;
    }

    private bool TryValidateKiss(out string error)
    {
        error = string.Empty;

        if (SelectedKissTransportKind is KissTransportKind.Tcp)
        {
            if (string.IsNullOrWhiteSpace(TcpHost))
            {
                error = Strings.Get("ValidationTcpHostRequired");
                return false;
            }

            if (TcpHost.Length > TcpKissTransportSettings.MaxHostLength)
            {
                error = Strings.Format("ValidationTcpHostTooLong", TcpKissTransportSettings.MaxHostLength);
                return false;
            }

            if (TcpPort is < 1 or > 65535)
            {
                error = Strings.Format("ValidationPortRange", 1, 65535);
                return false;
            }

            return true;
        }

        bool needsBluetoothDevice =
            (SelectedKissTransportKind is KissTransportKind.BluetoothLe && SelectedBleDevice is null) ||
            (SelectedKissTransportKind is KissTransportKind.BluetoothClassicSpp && SelectedSppDevice is null);

        if (needsBluetoothDevice)
        {
            error = Strings.Get("ValidationBluetoothDeviceRequired");
            return false;
        }

        return true;
    }

    internal PortSettingsEdit BuildSettings()
    {
        PortSettingsEdit settings = new()
        {
            Name = Name,
            IsRx = IsRx,
            IsTx = IsTx,
            ShowOnMap = ShowOnMap,
            AllowDigipeat = AllowDigipeat
        };

        if (SelectedPortSettingsType is PortType.AprsIs)
        {
            // Saving the form without re-entering a lost passcode keeps the port
            // receive-only: persisting an empty passcode would look configured while
            // every login would be rejected, which is worse than the honest marker.
            bool credentialsMissing = HasUnavailableCredentials && string.IsNullOrWhiteSpace(Passcode);
            settings = settings with
            {
                CredentialsUnavailable = credentialsMissing,
                TypeSettings = new AprsIsSettings
                {
                    Server = Server,
                    ServerPort = ServerPort,
                    Passcode = credentialsMissing ? AprsIsSettings.DefaultPasscode : Passcode,
                    Filter = FilterBuilder.Filter
                }
            };
        }
        else if (SelectedPortSettingsType is PortType.Kiss)
        {
            settings = settings with
            {
                TypeSettings = new KissSettings
                {
                    Transport = BuildKissTransportSettings()
                }
            };
        }
        else if (SelectedPortSettingsType is PortType.Afsk)
        {
            settings = settings with
            {
                TypeSettings = new SoundcardSettings
                {
                    PttMode = SelectedPttMode,
                    TxDelayMs = AfskTxDelayMs,
                    TxTailMs = AfskTxTailMs,
                    SlotTimeMs = AfskSlotTimeMs,
                    Persist = AfskPersist,
                    Mode = SelectedMode,
                    TuneOffset = Hertz.From(AfskTuneOffsetHz),
                    // The form has no FX.25 control yet, so it carries the stored preference
                    // through untouched instead of dropping an operator's opt-in on save.
                    Fx25 = _storedFx25
                }
            };
        }
        else if (SelectedPortSettingsType is PortType.Icom)
        {
            settings = settings with
            {
                TypeSettings = new IcomSettings()
            };
        }

        return settings;
    }

    private IKissTransportSettings BuildKissTransportSettings()
    {
        if (_storedTransport is not null && SelectedKissTransportKind == _storedTransportKind)
        {
            // The transport has no connector on this platform, so the editor cannot
            // build it from the form fields. Saving the rest of the port keeps the
            // stored transport verbatim rather than replacing it with a route the
            // operator never chose.
            return _storedTransport;
        }

        KissTransportKind kind = SelectedKissTransportKind;
        return kind switch
        {
            KissTransportKind.Tcp => new TcpKissTransportSettings
            {
                Host = string.IsNullOrWhiteSpace(TcpHost) ? TcpKissTransportSettings.DefaultHost : TcpHost,
                Port = TcpPort
            },
            KissTransportKind.BluetoothLe => BuildBluetoothLeTransportSettings(),
            KissTransportKind.BluetoothClassicSpp => new BluetoothClassicKissTransportSettings
            {
                DeviceAddress = SelectedSppDevice?.Address ?? string.Empty,
                DeviceName = SelectedSppDevice?.Name
            },
            KissTransportKind.Unknown => throw new InvalidOperationException(
                "A KISS port cannot be saved without a transport kind."),
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "Unsupported KISS transport kind.")
        };
    }

    private BluetoothLeKissTransportSettings BuildBluetoothLeTransportSettings()
    {
        Guid serviceUuid = BluetoothLeKissTransportSettings.DefaultServiceUuid;
        Guid rxCharacteristicUuid = BluetoothLeKissTransportSettings.DefaultRxCharacteristicUuid;
        Guid txCharacteristicUuid = BluetoothLeKissTransportSettings.DefaultTxCharacteristicUuid;

        if (SelectedBleDevice?.ServiceUuids.Contains(
                BluetoothLeKissTransportSettings.LoRaAprsTrackerServiceUuid) == true)
        {
            serviceUuid = BluetoothLeKissTransportSettings.LoRaAprsTrackerServiceUuid;
            rxCharacteristicUuid = BluetoothLeKissTransportSettings.LoRaAprsTrackerRxCharacteristicUuid;
            txCharacteristicUuid = BluetoothLeKissTransportSettings.LoRaAprsTrackerTxCharacteristicUuid;
        }

        return new BluetoothLeKissTransportSettings
        {
            DeviceAddress = SelectedBleDevice?.Address ?? string.Empty,
            DeviceName = SelectedBleDevice?.Name,
            ServiceUuid = serviceUuid,
            RxCharacteristicUuid = rxCharacteristicUuid,
            TxCharacteristicUuid = txCharacteristicUuid
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        GC.SuppressFinalize(this);

        _portTelemetry.ConnectionProgress -= OnConnectionProgress;

        // Cancel any in-flight BLE scan; its finally block disposes the CTS.
        CancellationTokenSource? cts = _bleScanCts;
        _bleScanCts = null;
        cts?.Cancel();
    }
}
