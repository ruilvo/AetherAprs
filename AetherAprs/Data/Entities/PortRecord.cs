// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Configuration;

namespace AetherAprs.Data.Entities;

/// <summary>
/// Persisted port configuration row.
/// </summary>
public sealed class PortRecord
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool IsEnabled { get; set; }

    public bool IsRx { get; set; } = true;

    public bool IsTx { get; set; } = true;

    public bool ShowOnMap { get; set; } = true;

    /// <summary>
    /// Whether received packets on this port may be digipeated to other ports.
    /// </summary>
    public bool AllowDigipeat { get; set; } = true;

    /// <summary>
    /// Discriminator for the port type: the stable storage string produced by
    /// <see cref="Data.Mappers.PortRecordMapper"/>, or null when the row has no settings.
    /// </summary>
    public string? Type { get; set; }

    public AprsIsSettingsRecord? AprsIs { get; set; }

    public KissSettingsRecord? Kiss { get; set; }

    public SoundcardSettingsRecord? Afsk { get; set; }
}

public sealed class AprsIsSettingsRecord
{
    public string Server { get; set; } = string.Empty;

    public int ServerPort { get; set; }

    public string Passcode { get; set; } = string.Empty;

    public string Filter { get; set; } = string.Empty;
}

public sealed class KissSettingsRecord
{
    /// <summary>
    /// Discriminator for the active KISS transport: "tcp", "bt-spp", or "ble".
    /// Required so EF can identify this optional owned type when nested transports exist.
    /// </summary>
    public string Transport { get; set; } = string.Empty;

    public TcpKissTransportRecord? Tcp { get; set; }

    public BluetoothClassicKissTransportRecord? BluetoothClassic { get; set; }

    public BluetoothLeKissTransportRecord? BluetoothLe { get; set; }
}

public sealed class SoundcardSettingsRecord
{
    // The defaults mirror SoundcardSettings so a row written by anything other than the
    // mapper (a hand edit, a future migration, a new caller) still yields a usable
    // modem instead of a zeroed slot time.
    /// <summary>
    /// PTT mode discriminator: 0 = VOX (radio keys itself), 1 = speaker-mic.
    /// </summary>
    public int PttMode { get; set; } = (int)SoundcardSettings.DefaultPttMode;

    public int TxDelayMs { get; set; } = SoundcardSettings.DefaultTxDelayMs;

    public int TxTailMs { get; set; } = SoundcardSettings.DefaultTxTailMs;

    public int SlotTimeMs { get; set; } = SoundcardSettings.DefaultSlotTimeMs;

    public int Persist { get; set; } = SoundcardSettings.DefaultPersist;

    /// <summary>
    /// Modem mode encoded as an int: 0 = Bell 202 1200 baud, etc.
    /// Nullable: existing rows have no value and default to Bell202_1200.
    /// </summary>
    public int? Mode { get; set; }

    /// <summary>
    /// Receiver tune offset in Hertz.
    /// Nullable: existing rows have no value and default to zero.
    /// </summary>
    public int? TuneOffsetHz { get; set; }

    /// <summary>
    /// Audio device identity: the platform's invariant form of the device this port uses.
    /// Nullable: existing rows have no value and default to the platform default.
    /// </summary>
    public string? DeviceId { get; set; }

    /// <summary>
    /// Whether outgoing frames are wrapped in an FX.25 envelope (ADR-0014).
    /// Nullable: existing rows have no value, which means off, so a database written by a
    /// build that predates FX.25 transmit keeps sending plain frames after the upgrade.
    /// </summary>
    public bool? Fx25TxEnabled { get; set; }
}

public sealed class TcpKissTransportRecord
{
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; }
}

public sealed class BluetoothClassicKissTransportRecord
{
    public string DeviceAddress { get; set; } = string.Empty;

    public string? DeviceName { get; set; }
}

public sealed class BluetoothLeKissTransportRecord
{
    public string DeviceAddress { get; set; } = string.Empty;

    public string? DeviceName { get; set; }

    public Guid ServiceUuid { get; set; }

    public Guid RxCharacteristicUuid { get; set; }

    public Guid TxCharacteristicUuid { get; set; }
}
