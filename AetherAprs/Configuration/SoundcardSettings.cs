// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Modems;
using AetherAprs.Models.Quantities;
using AetherAprs.Services.Audio;

namespace AetherAprs.Configuration;

/// <summary>
/// Soundcard AFSK-modem port-specific configuration.
/// </summary>
public sealed class SoundcardSettings : IPortTypeSettings
{
    public const PttMode DefaultPttMode = PttMode.Vox;
    public const int DefaultTxDelayMs = 300;
    public const int DefaultTxTailMs = 50;
    public const int DefaultSlotTimeMs = 100;
    public const int DefaultPersist = 63;
    public static ModemMode DefaultMode => ModemMode.Bell202_1200;
    public static Hertz DefaultTuneOffset => Hertz.Zero;

    /// <summary>
    /// Gets or sets how the transmitter is keyed. Default is <see cref="PttMode.Vox"/>,
    /// where the radio keys itself.
    /// </summary>
    public PttMode PttMode
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown PTT mode.");
            }

            field = value;
        }
    } = DefaultPttMode;

    /// <summary>
    /// Gets or sets the transmit delay in milliseconds: the time between keying
    /// PTT and starting audio, allowing the radio to ramp up.
    /// </summary>
    public int TxDelayMs
    {
        get;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "TX delay cannot be negative.");
            }

            field = value;
        }
    } = DefaultTxDelayMs;

    /// <summary>
    /// Gets or sets the transmit tail in milliseconds: the time audio keeps
    /// flowing after the packet before PTT is released.
    /// </summary>
    public int TxTailMs
    {
        get;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "TX tail cannot be negative.");
            }

            field = value;
        }
    } = DefaultTxTailMs;

    /// <summary>
    /// Gets or sets the channel-access slottime in milliseconds: the base interval
    /// used by the randomized p-persistent backoff before keying the transmitter.
    /// Zero disables the randomized backoff.
    /// </summary>
    public int SlotTimeMs
    {
        get;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Slottime cannot be negative.");
            }

            field = value;
        }
    } = DefaultSlotTimeMs;

    /// <summary>
    /// Gets or sets the p-persistence value (0-255) controlling how eagerly the modem
    /// transmits in each slottime. Higher values transmit sooner (255 = immediately).
    /// </summary>
    public int Persist
    {
        get;
        set
        {
            if (value is < 0 or > 255)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Persist must be in [0, 255].");
            }

            field = value;
        }
    } = DefaultPersist;

    /// <summary>
    /// Gets or sets the modem mode (e.g., Bell 202 1200 baud). Default is <see cref="ModemMode.Bell202_1200"/>.
    /// </summary>
    public ModemMode Mode
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown modem mode.");
            }

            field = value;
        }
    } = ModemMode.Bell202_1200;

    /// <summary>
    /// Gets or sets the receiver tune offset in Hertz. This tunes the receiver to
    /// compensate for transmitter/receiver frequency offset or crystal error.
    /// Default is zero (no offset).
    /// </summary>
    public Hertz TuneOffset { get; set; } = Hertz.Zero;

    /// <summary>
    /// Gets the audio device this port uses. When not explicitly set, the port uses
    /// the platform's default audio device.
    /// </summary>
    public AudioDeviceId DeviceId { get; set; } = AudioDeviceId.PlatformDefault;

    /// <summary>
    /// Gets or sets the FX.25 forward-error-correction preferences for this port. Null means
    /// the port has never been edited under a build that knows FX.25, which is the same
    /// thing as transmitting plain frames: off is the default (ADR-0014).
    /// </summary>
    public Fx25Settings? Fx25 { get; set; }

    /// <inheritdoc />
    public PortType Type => PortType.Afsk;

    /// <inheritdoc />
    public IPortTypeSettings Clone() => new SoundcardSettings
    {
        PttMode = PttMode,
        TxDelayMs = TxDelayMs,
        TxTailMs = TxTailMs,
        SlotTimeMs = SlotTimeMs,
        Persist = Persist,
        Mode = Mode,
        TuneOffset = TuneOffset,
        DeviceId = DeviceId,
        Fx25 = Fx25
    };
}

/// <summary>
/// FX.25 forward-error-correction preferences for a soundcard port (ADR-0014).
/// </summary>
/// <remarks>
/// A nested value on <see cref="SoundcardSettings"/> rather than a port type of its own:
/// FX.25 changes how a frame is transmitted, not what the port is. KISS ports have no
/// such setting at all, because the TNC owns their framing.
/// </remarks>
public sealed record Fx25Settings
{
    /// <summary>
    /// Gets a value indicating whether outgoing frames are wrapped in an FX.25 envelope.
    /// Off by default: with it off the emitted bit stream is byte-identical to a build
    /// that has no FX.25 transmit at all.
    /// </summary>
    public bool TransmitEnabled { get; init; }
}
