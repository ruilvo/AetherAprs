// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;

using AetherAprs.Models.Aprs;

namespace AetherAprs.Configuration.Settings;

/// <summary>
/// Field-level validation shared by the settings document the configuration
/// file binds into and the immutable snapshot the application reads.
/// </summary>
/// <remarks>
/// Both graphs enforce the same rules because both can receive unvalidated
/// input: the document receives raw configuration values, and a snapshot can be
/// produced by a caller that has not validated its input. Keeping the rules
/// here means the two can never drift apart.
/// </remarks>
internal static class SettingsValidation
{
    /// <summary>
    /// Maximum allowed length of an APRS callsign, excluding the SSID.
    /// </summary>
    public const int MaxCallsignLength = 6;

    /// <summary>
    /// Shortest packet retention window the operator may configure, in days.
    /// </summary>
    public const int MinPacketRetentionDays = 1;

    /// <summary>
    /// Longest packet retention window the operator may configure, in days.
    /// </summary>
    public const int MaxPacketRetentionDays = 3650;

    /// <summary>
    /// Smallest packet retention row bound the operator may configure.
    /// </summary>
    /// <remarks>
    /// Any positive bound is meaningful: it is a deliberate cap, not a target, so
    /// a small value simply keeps very little history.
    /// </remarks>
    public const int MinPacketRetentionMaxRows = 1;

    /// <summary>
    /// Largest packet retention row bound the operator may configure.
    /// </summary>
    public const int MaxPacketRetentionMaxRows = 5_000_000;

    /// <summary>
    /// Shortest custom display window the operator may configure, in hours.
    /// </summary>
    public const int MinCustomDisplayTimeRangeHours = 1;

    /// <summary>
    /// Longest custom display window the operator may configure, in hours.
    /// </summary>
    public const int MaxCustomDisplayTimeRangeHours = 100;

    /// <summary>
    /// Fewest retry attempts an unacknowledged message may wait for.
    /// </summary>
    public const int MinMessageMaxRetries = 0;

    /// <summary>
    /// Most retry attempts an unacknowledged message may wait for.
    /// </summary>
    public const int MaxMessageMaxRetries = 20;

    /// <summary>
    /// Shortest retry timeout the operator may configure, in seconds.
    /// </summary>
    /// <remarks>
    /// A shorter timeout than this would retry faster than the network can deliver a
    /// reply, which turns one unanswered message into a transmission storm.
    /// </remarks>
    public const int MinMessageRetryTimeoutSeconds = 5;

    /// <summary>
    /// Longest retry timeout the operator may configure, in seconds.
    /// </summary>
    public const int MaxMessageRetryTimeoutSeconds = 300;

    /// <summary>
    /// Shortest window an outbound message may stay eligible for delivery.
    /// </summary>
    public const int MinMessageExpiryMinutes = 1;

    /// <summary>
    /// Longest window an outbound message may stay eligible for delivery.
    /// </summary>
    public const int MaxMessageExpiryMinutes = 1440;

    /// <summary>
    /// Longest beacon comment the APRS position/status encoders accept.
    /// </summary>
    public const int MaxBeaconCommentLength = 43;

    /// <summary>
    /// Longest accepted digipeater path, matching the AX.25 digipeater field limit.
    /// </summary>
    public const int MaxDigipeaterPathHops = 8;

    /// <summary>
    /// Longest accepted offline map file path. Long enough for any platform path,
    /// short enough to reject a value that is clearly not a path.
    /// </summary>
    public const int MaxMbTilesFilePathLength = 260;

    /// <summary>
    /// Validates a beacon comment.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The value is longer than <see cref="MaxBeaconCommentLength"/>.
    /// </exception>
    public static string? BeaconComment(string? value)
    {
        if (value is not null && value.Length > MaxBeaconCommentLength)
        {
            throw new ArgumentException(
                $"Beacon comment cannot exceed {MaxBeaconCommentLength} characters.",
                nameof(value));
        }

        return value;
    }

    /// <summary>
    /// Validates a digipeater path and returns it unchanged.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A hop is not a callsign-SSID or the path has too many hops.
    /// </exception>
    public static string? DigipeaterPath(string? value) => IsValidDigipeaterPath(value)
            ? value
            : throw new ArgumentException(
                $"Digipeater path must be up to {MaxDigipeaterPathHops} comma-separated callsign-SSID hops.",
                nameof(value));

    /// <summary>
    /// Whether a digipeater path is one the AX.25 field can carry.
    /// An empty path is legal: it means no digipeaters.
    /// </summary>
    public static bool IsValidDigipeaterPath(string? value)
    {
        if (value is null || string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        string[] hops = value.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (hops.Length is 0 or > MaxDigipeaterPathHops)
        {
            return false;
        }

        foreach (string hop in hops)
        {
            // A trailing '*' marks a hop that has already been repeated.
            string candidate = hop.EndsWith('*') ? hop[..^1] : hop;
            if (!Models.Aprs.Callsign.TryParse(candidate, out _))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Normalizes and validates the offline map package path.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The value is longer than <see cref="MaxMbTilesFilePathLength"/> or contains a
    /// character the file system cannot accept.
    /// </exception>
    public static string MbTilesFilePath(string? value)
    {
        string path = value ?? string.Empty;

        if (path.Length > MaxMbTilesFilePathLength)
        {
            throw new ArgumentException(
                $"The map file path cannot exceed {MaxMbTilesFilePathLength} characters.",
                nameof(value));
        }

        foreach (char character in path)
        {
            if (char.IsControl(character) || Array.IndexOf(InvalidPathCharacters, character) >= 0)
            {
                throw new ArgumentException(
                    "The map file path contains an invalid character.",
                    nameof(value));
            }
        }

        return path;
    }

    private static readonly char[] InvalidPathCharacters = Path.GetInvalidPathChars();

    /// <summary>
    /// Validates the packet display window preset.
    /// </summary>
    public static PacketDisplayTimeRange DisplayTimeRange(PacketDisplayTimeRange value) =>
        EnsureDefined(value, "Display time range must be a known preset.");

    /// <summary>
    /// Validates the base map tile source.
    /// </summary>
    public static TileSourceType TileSource(TileSourceType value) =>
        EnsureDefined(value, "Map tile source must be online OpenStreetMap or offline MBTiles.");

    /// <summary>
    /// Validates the custom display window in hours.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinCustomDisplayTimeRangeHours"/>..
    /// <see cref="MaxCustomDisplayTimeRangeHours"/>.
    /// </exception>
    public static int CustomDisplayTimeRangeHours(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, MinCustomDisplayTimeRangeHours);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxCustomDisplayTimeRangeHours);
        return value;
    }

    /// <summary>
    /// Validates the message retry count.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinMessageMaxRetries"/>..
    /// <see cref="MaxMessageMaxRetries"/>.
    /// </exception>
    public static int MessageMaxRetries(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, MinMessageMaxRetries);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxMessageMaxRetries);
        return value;
    }

    /// <summary>
    /// Validates the message retry timeout in seconds.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinMessageRetryTimeoutSeconds"/>..
    /// <see cref="MaxMessageRetryTimeoutSeconds"/>.
    /// </exception>
    public static int MessageRetryTimeoutSeconds(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, MinMessageRetryTimeoutSeconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxMessageRetryTimeoutSeconds);
        return value;
    }

    /// <summary>
    /// Validates the message expiry window in minutes.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinMessageExpiryMinutes"/>..
    /// <see cref="MaxMessageExpiryMinutes"/>.
    /// </exception>
    public static int MessageExpiryMinutes(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, MinMessageExpiryMinutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxMessageExpiryMinutes);
        return value;
    }

    /// <summary>
    /// Validates the packet retention window in days.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinPacketRetentionDays"/>..
    /// <see cref="MaxPacketRetentionDays"/>.
    /// </exception>
    public static int PacketRetentionDays(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, MinPacketRetentionDays);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxPacketRetentionDays);
        return value;
    }

    /// <summary>
    /// Validates the packet retention row bound.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is outside <see cref="MinPacketRetentionMaxRows"/>..
    /// <see cref="MaxPacketRetentionMaxRows"/>.
    /// </exception>
    public static int PacketRetentionMaxRows(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, MinPacketRetentionMaxRows);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxPacketRetentionMaxRows);
        return value;
    }

    /// <summary>
    /// Validates and normalizes an APRS callsign.
    /// </summary>
    /// <remarks>
    /// The character grammar lives on <see cref="Models.Aprs.Callsign"/> because that
    /// type is what encodes the value into an AX.25 address. A second rule here would
    /// drift from it and accept a callsign the encoder later rejects. The station SSID
    /// is its own setting, so the <c>N0CALL-1</c> form is not accepted as a callsign.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The value is blank, longer than <see cref="MaxCallsignLength"/>, carries an
    /// SSID, or is not made of ASCII letters and digits.
    /// </exception>
    public static string Callsign(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Callsign cannot be empty.", nameof(value));
        }

        if (value.Length > MaxCallsignLength)
        {
            throw new ArgumentException(
                $"Callsign cannot exceed {MaxCallsignLength} characters.",
                nameof(value));
        }

        if (!Models.Aprs.Callsign.TryParse(value, out Models.Aprs.Callsign parsed)
            || parsed.Ssid is not null)
        {
            throw new ArgumentException(
                "Callsign must be 2-6 ASCII letters and digits, without an SSID.",
                nameof(value));
        }

        return parsed.Base;
    }

    /// <summary>
    /// Whether a value is one <see cref="Callsign(string)"/> accepts.
    /// </summary>
    /// <remarks>
    /// Exists for a page that has to show a message rather than catch an exception.
    /// It answers with the same rule instead of restating it.
    /// </remarks>
    public static bool IsValidCallsign(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxCallsignLength)
        {
            return false;
        }

        return Models.Aprs.Callsign.TryParse(value, out Models.Aprs.Callsign parsed)
            && parsed.Ssid is null;
    }

    /// <summary>
    /// Validates a station SSID.
    /// </summary>
    public static AprsSsid Ssid(AprsSsid value) =>
        EnsureDefined(value, "SSID must be between 0 and 15.");

    /// <summary>
    /// Validates a station symbol table.
    /// </summary>
    public static SymbolTable SymbolTable(SymbolTable value) =>
        EnsureDefined(value, "Symbol table must be '/' or '\\'.");

    /// <summary>
    /// Validates a station symbol code.
    /// </summary>
    public static SymbolCode SymbolCode(SymbolCode value) =>
        EnsureDefined(value, "Symbol code must be printable ASCII (33-126).");

    /// <summary>
    /// Validates an optional station symbol overlay.
    /// </summary>
    public static SymbolCode? SymbolOverlay(SymbolCode? value) =>
        value is null ? null : EnsureDefined(value.Value, "Symbol overlay must be printable ASCII (33-126).");

    /// <summary>
    /// Validates the wire encoding used for transmitted position reports.
    /// </summary>
    /// <remarks>
    /// An out-of-range enum value must not reach the serializer: its default
    /// branch would silently emit an uncompressed report that the operator never
    /// selected, and the packet would carry the wrong precision.
    /// </remarks>
    public static PositionFormat PositionFormat(PositionFormat value) =>
        EnsureDefined(value, "Position format must be uncompressed, compressed, or Mic-E.");

    private static T EnsureDefined<T>(T value, string message)
        where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, message);
        }

        return value;
    }
}
