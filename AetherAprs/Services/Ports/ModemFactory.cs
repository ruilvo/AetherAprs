// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Configuration.Settings;
using AetherAprs.Models;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Modems.Afsk;
using AetherAprs.Modems.Aprs;
using AetherAprs.Modems.Kiss;
using AetherAprs.Services.Audio;
using AetherAprs.Services.Configuration;
using AetherAprs.Services.Location;
using AetherAprs.Services.Platform;
using AetherAprs.Transports.Kiss;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Services.Ports;

/// <summary>
/// Builds the modem for a port from its configured transport settings.
/// </summary>
/// <remarks>
/// The factory is the only place that maps <see cref="IPortTypeSettings"/> onto a
/// concrete modem. It also performs the runtime-dependent work that must happen
/// immediately before connecting, such as resolving the APRS-IS filter against the
/// current position.
/// </remarks>
public sealed class ModemFactory(
    IKissStreamFactory kissStreamFactory,
    IConfigurationService configurationService,
    IAudioSessionFactory audioSessionFactory,
    IPttKeyerFactory pttKeyerFactory,
    ILoggerFactory loggerFactory,
    ILocationTrackingService? locationTrackingService = null) : IModemFactory
{
    /// <inheritdoc />
    public async Task<IPortModem> CreateAsync(PortConfig port, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(port);

        return await CreateAsync(port, KissConnectionContext.None, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IPortModem> CreateAsync(
        PortConfig port,
        KissConnectionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(port);

        return port.TypeSettings switch
        {
            AprsIsSettings aprsIs => CreateAprsIsModem(aprsIs),
            KissSettings kiss => await CreateKissModemAsync(kiss, context, cancellationToken).ConfigureAwait(false),
            SoundcardSettings afsk => await CreateAfskModemAsync(afsk, cancellationToken).ConfigureAwait(false),
            null => throw new InvalidOperationException(
                $"Port '{port.Name}' has no type settings, so no modem can be created."),
            var unsupported => throw new NotSupportedException(
                $"No modem is available for settings type '{unsupported.GetType().Name}' " +
                $"(port '{port.Name}').")
        };
    }

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The modem is handed to the OwnedPortModem wrapper, which disposes it when the port closes.")]
    private IPortModem CreateAprsIsModem(AprsIsSettings settings)
    {
        Callsign callsign = ResolveCallsign();

        // Resolve runtime-dependent filter directives (drop a no-op all-types t/,
        // and turn m/ into a fixed r/ range around the current position) just
        // before connecting, because the position moves between sessions.
        LocationData? location = locationTrackingService?.CurrentLocation;
        string filter = AprsIsFilter.NormalizeForConnection(
            settings.Filter,
            location?.Location.Latitude,
            location?.Location.Longitude);

        AprsIsModem modem = new(
            settings.Server,
            settings.ServerPort,
            callsign,
            settings.Passcode,
            filter,
            loggerFactory.CreateLogger<AprsIsModem>());

        return new OwnedPortModem(modem, "APRS-IS");
    }

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "OwnedPortModem owns both the APRS wrapper and the KISS modem; the factory disposes the stream when the wrapper cannot be built.")]
    private async Task<IPortModem> CreateKissModemAsync(
        KissSettings settings,
        KissConnectionContext context,
        CancellationToken cancellationToken)
    {
        Stream stream = await kissStreamFactory
            .OpenAsync(settings, context, cancellationToken)
            .ConfigureAwait(false);

        KissModem kissModem;
        try
        {
            kissModem = new KissModem(stream, loggerFactory);
        }
        catch
        {
            // The factory created the stream, so it must not leak it when the
            // modem cannot be built on top of it.
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        AprsRfModem modem = new(kissModem, loggerFactory);

        // The KISS modem owns the stream and must be disposed after the APRS
        // wrapper has unsubscribed and stopped.
        return new OwnedPortModem(modem, "KISS", kissModem);
    }

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The modem is handed to the OwnedPortModem wrapper, which disposes it and its two audio sessions when the port closes.")]
    private async Task<IPortModem> CreateAfskModemAsync(
        SoundcardSettings settings,
        CancellationToken cancellationToken)
    {
        // Use the port's configured device instead of always using the platform default.
        // The lease acquired by PortSessionManager ensures exclusive access.
        AudioDeviceSelection selection = settings.DeviceId.Value == AudioDeviceId.PlatformDefault.Value
            ? AudioDeviceSelection.Default
            : new AudioDeviceSelection(settings.DeviceId, SampleRate.CdAudio);

        IAudioCaptureSession capture = await audioSessionFactory
            .OpenCaptureAsync(selection, cancellationToken)
            .ConfigureAwait(false);

        IAudioPlaybackSession playback;
        try
        {
            playback = await audioSessionFactory
                .OpenPlaybackAsync(selection, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // The factory opened the capture session, so it must not leak it when the
            // modem cannot be built on top of it.
            await capture.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        AfskModem modem = new(
            capture,
            playback,
            pttKeyerFactory.Create(settings.PttMode),
            settings,
            loggerFactory);

        return new OwnedPortModem(modem, "AFSK");
    }

    private Callsign ResolveCallsign()
    {
        // The settings type validates the callsign when it is set, so the value
        // here is already a well-formed station identity or the modem start fails
        // with the same validation error the operator sees elsewhere.
        AprsSettings aprs = configurationService.Current.Aprs;
        int ssid = (int)aprs.Ssid;
        return new Callsign(aprs.Callsign, ssid > 0 ? ssid : null);
    }
}

/// <summary>
/// Adapts a modem to <see cref="IPortModem"/> and disposes the transport resources
/// that were created alongside it.
/// </summary>
internal sealed class OwnedPortModem(
    IAprsModem modem,
    string transportName,
    IAsyncDisposable? ownedTransport = null) : IPortModem
{
    private bool _disposed;

    /// <inheritdoc />
    public string TransportName { get; } = transportName;

    /// <inheritdoc />
    public ModemCapabilities Capabilities => modem.Capabilities;

    /// <inheritdoc />
    public ModemStatistics? Statistics => modem.Statistics;

    /// <inheritdoc />
    public event EventHandler<AprsPacket>? PacketReceived
    {
        add => modem.PacketReceived += value;
        remove => modem.PacketReceived -= value;
    }

    /// <inheritdoc />
    public event EventHandler<Exception>? ReceiveError
    {
        add => modem.ReceiveError += value;
        remove => modem.ReceiveError -= value;
    }

    /// <inheritdoc />
    public void Start() => modem.Start();

    /// <inheritdoc />
    public Task StopAsync() => modem.StopAsync();

    /// <inheritdoc />
    public Task SendAsync(AprsPacket packet, CancellationToken cancellationToken = default) =>
        modem.SendAsync(packet, cancellationToken);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (modem is IAsyncDisposable modemDisposable)
            {
                await modemDisposable.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (ownedTransport is not null)
            {
                await ownedTransport.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
