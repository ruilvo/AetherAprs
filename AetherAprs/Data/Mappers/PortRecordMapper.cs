// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;
using AetherAprs.Data.Entities;
using AetherAprs.Models.Quantities;
using AetherAprs.Modems;
using AetherAprs.Services.Audio;

using Microsoft.Extensions.Logging;

namespace AetherAprs.Data.Mappers;

internal static class PortRecordMapper
{
    public static PortRecord ToRecord(PortConfig port) => ToRecord(port, (port.TypeSettings as AprsIsSettings)?.Passcode);

    public static PortRecord ToRecord(PortConfig port, string? protectedPasscode)
    {
        PortRecord record = new()
        {
            Id = port.Id,
            Name = port.Name,
            IsEnabled = port.IsEnabled,
            IsRx = port.IsRx,
            IsTx = port.IsTx,
            ShowOnMap = port.ShowOnMap,
            AllowDigipeat = port.AllowDigipeat
        };
        ApplyTypeSettings(record, port.TypeSettings, protectedPasscode);
        return record;
    }

    /// <summary>
    /// Converts a stored row to the domain shape.
    /// </summary>
    /// <param name="record">The stored row.</param>
    /// <param name="logger">
    /// Optional logger. A discriminator the mapper does not recognize is reported
    /// here instead of silently producing a port with no settings.
    /// </param>
    public static PortConfig ToConfig(PortRecord record, ILogger? logger = null) => new()
    {
        Id = record.Id,
        Name = record.Name,
        IsEnabled = record.IsEnabled,
        IsRx = record.IsRx,
        IsTx = record.IsTx,
        ShowOnMap = record.ShowOnMap,
        AllowDigipeat = record.AllowDigipeat,
        TypeSettings = ToTypeSettings(record, logger)
    };

    public static void CopyTo(PortRecord target, PortConfig port) => CopyTo(target, port, (port.TypeSettings as AprsIsSettings)?.Passcode);

    public static void CopyTo(PortRecord target, PortConfig port, string? protectedPasscode)
    {
        target.Name = port.Name;
        target.IsEnabled = port.IsEnabled;
        target.IsRx = port.IsRx;
        target.IsTx = port.IsTx;
        target.ShowOnMap = port.ShowOnMap;
        target.AllowDigipeat = port.AllowDigipeat;
        ApplyTypeSettings(target, port.TypeSettings, protectedPasscode);
    }

    private static void ApplyTypeSettings(
        PortRecord record,
        IPortTypeSettings? typeSettings,
        string? protectedPasscode)
    {
        switch (typeSettings)
        {
            case null:
                record.Type = null;
                record.AprsIs = null;
                record.Kiss = null;
                record.Afsk = null;
                record.Icom = null;
                break;
            case AprsIsSettings aprsIs:
                record.Type = ToStorageString(aprsIs.Type);
                record.AprsIs = new AprsIsSettingsRecord
                {
                    Server = aprsIs.Server,
                    ServerPort = aprsIs.ServerPort,
                    Passcode = protectedPasscode ?? aprsIs.Passcode,
                    Filter = aprsIs.Filter
                };
                record.Kiss = null;
                record.Afsk = null;
                record.Icom = null;
                break;
            case SoundcardSettings afsk:
                record.Type = ToStorageString(afsk.Type);
                record.AprsIs = null;
                record.Kiss = null;
                record.Icom = null;
                record.Afsk = new SoundcardSettingsRecord
                {
                    PttMode = (int)afsk.PttMode,
                    TxDelayMs = afsk.TxDelayMs,
                    TxTailMs = afsk.TxTailMs,
                    SlotTimeMs = afsk.SlotTimeMs,
                    Persist = afsk.Persist,
                    // The mode is stored as its explicit numeric value (ADR-0007); a port
                    // that never had one is null and loads as the default mode.
                    Mode = (int)afsk.Mode,
                    // The operator's manual tuning shift, whole hertz. Zero is stored as
                    // zero rather than null so an explicit "tuned to nominal" survives.
                    TuneOffsetHz = (int)Math.Round(afsk.TuneOffset.Value, MidpointRounding.AwayFromZero),
                    DeviceId = afsk.DeviceId.Value != AudioDeviceId.PlatformDefault.Value ? afsk.DeviceId.Value : null,
                    // A port that never had an FX.25 preference keeps a null rather than a
                    // stored false, so the column distinguishes "not chosen" from "off" for
                    // a later schema change without changing what either one transmits.
                    Fx25TxEnabled = afsk.Fx25?.TransmitEnabled
                };
                break;
            case KissSettings kiss:
                record.Type = ToStorageString(kiss.Type);
                record.AprsIs = null;
                record.Afsk = null;
                record.Icom = null;
                record.Kiss = new KissSettingsRecord
                {
                    Transport = kiss.Transport switch
                    {
                        TcpKissTransportSettings => "tcp",
                        BluetoothClassicKissTransportSettings => "bt-spp",
                        BluetoothLeKissTransportSettings => "ble",
                        _ => string.Empty
                    },
                    Tcp = kiss.Transport as TcpKissTransportSettings is { } tcp
                        ? new TcpKissTransportRecord { Host = tcp.Host, Port = tcp.Port }
                        : null,
                    BluetoothClassic = kiss.Transport as BluetoothClassicKissTransportSettings is { } classic
                        ? new BluetoothClassicKissTransportRecord
                        {
                            DeviceAddress = classic.DeviceAddress,
                            DeviceName = classic.DeviceName
                        }
                        : null,
                    BluetoothLe = kiss.Transport as BluetoothLeKissTransportSettings is { } ble
                        ? new BluetoothLeKissTransportRecord
                        {
                            DeviceAddress = ble.DeviceAddress,
                            DeviceName = ble.DeviceName,
                            ServiceUuid = ble.ServiceUuid,
                            RxCharacteristicUuid = ble.RxCharacteristicUuid,
                            TxCharacteristicUuid = ble.TxCharacteristicUuid
                        }
                        : null
                };
                break;
            case IcomSettings icom:
                record.Type = ToStorageString(icom.Type);
                record.AprsIs = null;
                record.Kiss = null;
                record.Afsk = null;
                record.Icom = new IcomSettingsRecord
                {
                    // The mode is stored as its explicit numeric value (ADR-0007), the same
                    // way a soundcard port stores it.
                    Mode = (int)icom.Mode,
                    Link = icom.Link switch
                    {
                        IcomNetworkLinkSettings => "net",
                        _ => string.Empty
                    },
                    Network = icom.Link as IcomNetworkLinkSettings is { } net
                        ? new IcomNetworkLinkRecord { Host = net.Host, Port = net.Port }
                        : null
                };
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(typeSettings),
                    typeSettings,
                    "Unknown port settings type.");
        }
    }

    private static IPortTypeSettings? ToTypeSettings(PortRecord record, ILogger? logger)
    {
        if (record.Type is null)
        {
            return null;
        }

        if (!TryParsePortType(record.Type, out PortType type))
        {
            ReportUnusable(logger, record, $"type '{record.Type}' is not supported");
            return null;
        }

        switch (type)
        {
            case PortType.AprsIs:
                if (record.AprsIs is { } aprsIs)
                {
                    return new AprsIsSettings
                    {
                        Server = aprsIs.Server,
                        ServerPort = aprsIs.ServerPort,
                        Passcode = aprsIs.Passcode,
                        Filter = aprsIs.Filter
                    };
                }

                ReportUnusable(logger, record, "APRS-IS settings are missing from the row");
                return null;

            case PortType.Kiss:
                // Keep the KISS shape even when the transport cannot be read, so the
                // operator still edits a KISS port instead of an untyped one.
                return new KissSettings { Transport = ToKissTransport(record, logger) };

            case PortType.Afsk:
                if (record.Afsk is null)
                {
                    ReportUnusable(logger, record, "AFSK settings are missing from the row; defaults were applied");
                }

                int pttMode = record.Afsk?.PttMode ?? (int)SoundcardSettings.DefaultPttMode;
                if (!Enum.IsDefined((PttMode)pttMode))
                {
                    ReportUnusable(logger, record, $"AFSK PTT mode {pttMode} is not supported; the default was applied");
                    pttMode = (int)SoundcardSettings.DefaultPttMode;
                }

                // A missing mode column is a row written before the mode existed, which is
                // exactly the historical Bell 202 port: it loads as the default mode rather
                // than as an error. A stored value the enum does not know is reported.
                int modemMode = record.Afsk?.Mode ?? (int)SoundcardSettings.DefaultMode;
                if (!Enum.IsDefined((ModemMode)modemMode))
                {
                    ReportUnusable(logger, record, $"AFSK modem mode {modemMode} is not supported; the default was applied");
                    modemMode = (int)SoundcardSettings.DefaultMode;
                }

                Hertz tuneOffset = record.Afsk?.TuneOffsetHz is { } storedOffset
                    ? Hertz.From(Math.Max(0.0, storedOffset))
                    : SoundcardSettings.DefaultTuneOffset;

                AudioDeviceId deviceId = AudioDeviceId.TryCreate(record.Afsk?.DeviceId, out AudioDeviceId id)
                    ? id
                    : AudioDeviceId.PlatformDefault;

                return new SoundcardSettings
                {
                    PttMode = (PttMode)pttMode,
                    TxDelayMs = ClampNonNegative(record.Afsk?.TxDelayMs, SoundcardSettings.DefaultTxDelayMs, logger, record, "TX delay"),
                    TxTailMs = ClampNonNegative(record.Afsk?.TxTailMs, SoundcardSettings.DefaultTxTailMs, logger, record, "TX tail"),
                    SlotTimeMs = ClampNonNegative(record.Afsk?.SlotTimeMs, SoundcardSettings.DefaultSlotTimeMs, logger, record, "slottime"),
                    Persist = ClampPersist(record.Afsk?.Persist, logger, record),
                    Mode = (ModemMode)modemMode,
                    TuneOffset = tuneOffset,
                    DeviceId = deviceId,
                    // A null column is a row written before FX.25 transmit existed, which is
                    // exactly the operator who never opted in: it loads as off, not as an
                    // error and not as missing settings (ADR-0014 rule 2).
                    Fx25 = new Fx25Settings { TransmitEnabled = record.Afsk?.Fx25TxEnabled ?? false }
                };

            case PortType.Icom:
                int icomMode = record.Icom?.Mode ?? (int)IcomSettings.DefaultMode;
                if (!Enum.IsDefined((ModemMode)icomMode))
                {
                    ReportUnusable(logger, record, $"Icom modem mode {icomMode} is not supported; the default was applied");
                    icomMode = (int)IcomSettings.DefaultMode;
                }

                // The Icom shape is kept even when the link cannot be read, so the operator
                // still edits an Icom port instead of an untyped one — the KISS behaviour.
                return new IcomSettings
                {
                    Mode = (ModemMode)icomMode,
                    Link = ToIcomLink(record, logger)
                };

            default:
                throw new ArgumentOutOfRangeException(nameof(record), type, "Unknown port type.");
        }
    }

    /// <summary>
    /// Parses the persisted discriminator without inventing a type for an
    /// unrecognized value.
    /// </summary>
    /// <param name="value">The stored discriminator.</param>
    /// <param name="type">The parsed type, or the default when parsing fails.</param>
    /// <returns>Whether the value names a known port type.</returns>
    internal static bool TryParsePortType(string value, out PortType type)
    {
        switch (value)
        {
            case "aprs-is":
                type = PortType.AprsIs;
                return true;
            case "kiss":
                type = PortType.Kiss;
                return true;
            case "afsk":
                type = PortType.Afsk;
                return true;
            case "icom":
                type = PortType.Icom;
                return true;
            default:
                // An unknown stored value is expected input, not a programming
                // error; the caller reports it and leaves the port untyped.
                type = default;
                return false;
        }
    }

    /// <summary>
    /// Produces the persisted discriminator for a known port type.
    /// </summary>
    /// <param name="type">The port type.</param>
    /// <returns>The stable stored string.</returns>
    internal static string ToStorageString(PortType type) => type switch
    {
        PortType.AprsIs => "aprs-is",
        PortType.Kiss => "kiss",
        PortType.Afsk => "afsk",
        PortType.Icom => "icom",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown port type.")
    };

    private static IKissTransportSettings? ToKissTransport(PortRecord record, ILogger? logger)
    {
        if (record.Kiss is not { } kiss)
        {
            ReportUnusable(logger, record, "KISS settings are missing from the row");
            return null;
        }

        if (string.IsNullOrEmpty(kiss.Transport))
        {
            // A port that never had a transport chosen is still a KISS port.
            return null;
        }

        if (kiss.Transport == "tcp" && kiss.Tcp is { } tcp)
        {
            return new TcpKissTransportSettings { Host = tcp.Host, Port = tcp.Port };
        }

        if (kiss.Transport == "bt-spp" && kiss.BluetoothClassic is { } classic)
        {
            return new BluetoothClassicKissTransportSettings
            {
                DeviceAddress = classic.DeviceAddress,
                DeviceName = classic.DeviceName
            };
        }

        if (kiss.Transport == "ble" && kiss.BluetoothLe is { } ble)
        {
            return new BluetoothLeKissTransportSettings
            {
                DeviceAddress = ble.DeviceAddress,
                DeviceName = ble.DeviceName,
                ServiceUuid = ble.ServiceUuid,
                RxCharacteristicUuid = ble.RxCharacteristicUuid,
                TxCharacteristicUuid = ble.TxCharacteristicUuid
            };
        }

        ReportUnusable(logger, record, $"KISS transport '{kiss.Transport}' is not supported");
        return null;
    }

    /// <summary>
    /// Reads the stored Icom link. A row without a usable link still yields an Icom
    /// settings object, exactly as a KISS port with no usable transport does, so the
    /// editor can show the port's type and let the operator repair it.
    /// </summary>
    private static IIcomLinkSettings? ToIcomLink(PortRecord record, ILogger? logger)
    {
        if (record.Icom is not { } icom)
        {
            ReportUnusable(logger, record, "Icom settings are missing from the row");
            return null;
        }

        if (string.IsNullOrEmpty(icom.Link))
        {
            // A port that never had a link chosen is still an Icom port.
            return null;
        }

        if (icom.Link == "net" && icom.Network is { } network && !string.IsNullOrWhiteSpace(network.Host))
        {
            if (network.Port is < 1 or > 65535)
            {
                ReportUnusable(
                    logger,
                    record,
                    $"Icom network port {network.Port} is outside 1-65535; the default was applied");
                return new IcomNetworkLinkSettings { Host = network.Host, Port = IcomNetworkLinkSettings.DefaultPort };
            }

            return new IcomNetworkLinkSettings { Host = network.Host, Port = network.Port };
        }

        ReportUnusable(logger, record, $"Icom link '{icom.Link}' is not supported");
        return null;
    }

    private static int ClampNonNegative(int? stored, int fallback, ILogger? logger, PortRecord record, string field)
    {
        if (stored is not { } value)
        {
            return fallback;
        }

        if (value >= 0)
        {
            return value;
        }

        ReportUnusable(logger, record, $"AFSK {field} {value} is negative; the default was applied");
        return fallback;
    }

    private static int ClampPersist(int? stored, ILogger? logger, PortRecord record)
    {
        if (stored is not { } value)
        {
            return SoundcardSettings.DefaultPersist;
        }

        if (value is >= 0 and <= 255)
        {
            return value;
        }

        ReportUnusable(logger, record, $"AFSK persistence {value} is outside 0-255; the default was applied");
        return SoundcardSettings.DefaultPersist;
    }

    private static void ReportUnusable(ILogger? logger, PortRecord record, string reason) =>
        logger?.LogWarning(
            "Stored port {PortName} ({PortId}) cannot be interpreted: {Reason}. It loads without usable settings until it is edited.",
            record.Name,
            record.Id,
            reason);
}
