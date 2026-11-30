// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;

namespace AetherAprs.Modems.Aprs;

/// <summary>
/// Static parser for APRS info fields. Decodes the APRS application-layer
/// info field string into typed packet objects.
/// </summary>
/// <remarks>
/// This handles only the APRS info field format (e.g. <c>!DDMM.mmX/DDDMM.mmYC...</c>).
/// For AX.25 frame decoding, use <see cref="Ax25Parser"/>.
/// </remarks>
public static class AprsInfoFieldParser
{
    /// <summary>
    /// Parses an APRS info field string into a typed <see cref="AprsPacket"/>.
    /// </summary>
    /// <param name="info">The APRS info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="destination">The destination station address.</param>
    /// <param name="path">The digipeater path.</param>
    /// <returns>A typed APRS packet.</returns>
    public static AprsPacket ParseInfoField(string info, AprsAddress source, AprsAddress destination, IReadOnlyList<Callsign>? path = null)
    {
        path ??= [];

        if (string.IsNullOrEmpty(info))
        {
            return new UnknownPacket
            {
                Source = source,
                Destination = destination,
                Path = path,
                Raw = info ?? string.Empty
            };
        }

        char typeId = info[0];

        return typeId switch
        {
            '!' or '=' => ParsePosition(info, source, destination, path, hasTimestamp: false),
            '@' or '/' => ParsePosition(info, source, destination, path, hasTimestamp: true),
            ';' => ParseObjectPosition(info, source, destination, path),
            ')' => ParseItem(info, source, destination, path),
            '}' => ParseThirdParty(info, source, destination, path),
            '?' => ParseQuery(info, source, destination, path),
            '$' => ParseRawGps(info, source, destination, path),
            ':' => ParseMessage(info, source, destination, path),
            '>' => ParseStatus(info, source, destination, path),
            '_' => ParseWeather(info, source, destination, path),
            '<' => ParseCapabilities(info, source, destination, path),
            'T' => info.Length > 1 && info[1] == '#'
                ? ParseTelemetry(info, source, destination, path)
                : new UnknownPacket { Source = source, Destination = destination, Path = path, Raw = info },
            '\'' or '`' => ParseMicE(info, source, destination, path),
            _ => new UnknownPacket
            {
                Source = source,
                Destination = destination,
                Path = path,
                Raw = info
            }
        };
    }

    /// <summary>
    /// Parses an APRS position packet from the info field string.
    /// </summary>
    /// <param name="info">The APRS info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="dest">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <param name="hasTimestamp">Indicates if the packet has a timestamp.</param>
    /// <returns>The parsed APRS position packet.</returns>
    private static AprsPacket ParsePosition(string info, AprsAddress source, AprsAddress dest, IReadOnlyList<Callsign> path, bool hasTimestamp)
    {
        int pos = 1; // skip type identifier

        // Skip timestamp if present: @DDHHMMz/ or /DDHHMMz/
        if (hasTimestamp)
        {
            if (pos + 7 >= info.Length)
            {
                return AsUnknown(info, source, dest, [.. path]);
            }

            pos += 7; // skip DDHHMMz or DDHHMM/ (7 chars)
        }

        // Prefer compressed position (aprslib-style) before uncompressed.
        if (TryParseCompressedPosition(info, pos, source, dest, path, out PositionPacket? compressed))
        {
            return compressed;
        }

        // Parse latitude: DDMM.mmX (variable length, find direction char)
        int latEnd = pos;
        while (latEnd < info.Length && info[latEnd] != 'N' && info[latEnd] != 'S')
        {
            latEnd++;
        }

        if (latEnd >= info.Length || latEnd - pos < 6)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        // Include direction char
        latEnd++;

        if (!TryParseLatitude(info.AsSpan(pos, latEnd - pos), out double latitude, out int latPrecision))
        {
            return AsUnknown(info, source, dest, [.. path]);
        }
        pos = latEnd;

        // Parse the separator between lat and lon.
        // '/' = primary table (no overlay)
        // '\' = alternate table (no overlay)
        // Otherwise: overlay character, optionally followed by table indicator
        // If only overlay with no table indicator, assume alternate table

        SymbolTable symbolTable;
        char? overlay = null;

        if (pos >= info.Length)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        if (info[pos] == '/')
        {
            symbolTable = SymbolTable.Primary;
            pos++;
        }
        else if (info[pos] == '\\')
        {
            symbolTable = SymbolTable.Alternate;
            pos++;
        }
        else
        {
            // Overlay character before the table indicator (or longitude if no explicit table)
            overlay = info[pos];
            pos++;

            if (pos >= info.Length)
            {
                return AsUnknown(info, source, dest, [.. path]);
            }

            // Check if next char is explicit table indicator
            if (info[pos] == '/')
            {
                symbolTable = SymbolTable.Primary;
                pos++;
            }
            else if (info[pos] == '\\')
            {
                symbolTable = SymbolTable.Alternate;
                pos++;
            }
            else
            {
                // No explicit table indicator - longitude starts here
                // Overlay without explicit table implies alternate table
                symbolTable = SymbolTable.Alternate;
                // Don't increment pos - longitude parsing starts at current position
            }
        }

        // Parse longitude: DDDMM.mmY (variable length, find direction char)
        int lonEnd = pos;
        while (lonEnd < info.Length && info[lonEnd] != 'E' && info[lonEnd] != 'W')
        {
            lonEnd++;
        }

        if (lonEnd >= info.Length || lonEnd - pos < 7)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        // Include direction char
        lonEnd++;

        if (!TryParseLongitude(info.AsSpan(pos, lonEnd - pos), out double longitude, out int lonPrecision))
        {
            return AsUnknown(info, source, dest, [.. path]);
        }
        pos = lonEnd;

        // Parse symbol code (1 char) and optional comment
        SymbolCode symbolCode;
        string? comment = null;

        if (pos < info.Length)
        {
            symbolCode = info[pos].ToSymbolCode();
            pos++;

            if (pos < info.Length)
            {
                comment = info[pos..];
            }
        }
        else
        {
            symbolCode = SymbolCode.Space;
        }

        return new PositionPacket
        {
            Source = source,
            Destination = dest,
            Path = path,
            Raw = info,
            Location = new Geo.Coordinate(latitude, longitude),
            Symbol = new Symbol(symbolTable, symbolCode, overlay),
            Comment = comment,
            Precision = Math.Min(latPrecision, lonPrecision),
            Course = null,
            Speed = null,
            Altitude = null,
            Timestamp = null
        };
    }

    /// <summary>
    /// Tries to parse a compressed APRS position packet from the info field string.
    /// </summary>
    /// <param name="info">The APRS info field string.</param>
    /// <param name="pos">The starting position in the info string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="dest">The destination station address.</param>
    /// <param name="path">The digipeater path.</param>
    /// <param name="packet">The parsed APRS position packet, if successful.</param>
    /// <returns>True if the packet was successfully parsed, false otherwise.</returns>
    private static bool TryParseCompressedPosition(
        string info,
        int pos,
        AprsAddress source,
        AprsAddress dest,
        IReadOnlyList<Callsign> path,
        out PositionPacket packet)
    {
        packet = null!;

        if (info.Length - pos < 13)
        {
            return false;
        }

        // Uncompressed DDMM.mmN/S can collide with overlay+base91; prefer uncompressed.
        if (LooksLikeUncompressedPosition(info, pos))
        {
            return false;
        }

        ReadOnlySpan<char> span = info.AsSpan(pos, 13);

        // Compressed shape: table/overlay + 8 base91 + symbol + csT (aprslib-style).
        char tableOrOverlay = span[0];
        bool isPrimary = tableOrOverlay == '/';
        bool isAlternate = tableOrOverlay == '\\';
        bool isOverlay = IsCompressedOverlayChar(tableOrOverlay);
        if (!isPrimary && !isAlternate && !isOverlay)
        {
            return false;
        }

        for (int i = 1; i <= 8; i++)
        {
            if (span[i] is < '!' or > '|')
            {
                return false;
            }
        }

        if (span[9] is < '!' or > '{')
        {
            return false;
        }

        for (int i = 10; i <= 12; i++)
        {
            if (span[i] is < ' ' or > '|')
            {
                return false;
            }
        }

        if (!TryDecodeBase91(span.Slice(1, 4), out int latN) ||
            !TryDecodeBase91(span.Slice(5, 4), out int lonN))
        {
            return false;
        }

        // APRS compressed position (base-91, 4 characters each, 0..810000).
        // Decode per APRS spec:
        //   latitude  = 90  - latN / 380926
        //   longitude = -180 + lonN / 190463
        // There is only one encoding: no magnitude-based alternatives exist.
        double latitude = 90.0 - latN / 380926.0;
        double longitude = -180.0 + lonN / 190463.0;

        SymbolTable symbolTable;
        char? overlay = null;
        if (isPrimary)
        {
            symbolTable = SymbolTable.Primary;
        }
        else if (isAlternate)
        {
            symbolTable = SymbolTable.Alternate;
        }
        else
        {
            symbolTable = SymbolTable.Alternate;
            overlay = tableOrOverlay;
        }

        SymbolCode symbolCode = span[9].ToSymbolCode();

        double? course = null;
        double? speed = null;
        double? altitude = null;

        int c1 = span[10] - 33;
        int s1 = span[11] - 33;
        int ctype = span[12] - 33;

        // Space char yields -1; skip course/speed/altitude when either is missing.
        if (c1 != -1 && s1 != -1)
        {
            if ((ctype & 0x18) == 0x10)
            {
                altitude = AprsUnits.DecodeCompressedAltitude(c1, s1);
            }
            else if (c1 is >= 0 and <= 89)
            {
                course = c1 == 0 ? 360 : c1 * 4.0;
                speed = AprsUnits.DecodeCompressedSpeed(s1);
            }
        }

        string? comment = null;
        if (info.Length > pos + 13)
        {
            string remaining = info[(pos + 13)..];
            if (remaining.Length > 0)
            {
                comment = remaining;
            }
        }

        packet = new PositionPacket
        {
            Source = source,
            Destination = dest,
            Path = path,
            Raw = info,
            Location = new Geo.Coordinate(latitude, longitude),
            Symbol = new Symbol(symbolTable, symbolCode, overlay),
            Comment = comment,
            Precision = 3,
            Course = course,
            Speed = speed,
            Altitude = altitude,
            Timestamp = null
        };
        return true;
    }

    /// <summary>
    /// Checks if the info string at the given position looks like an uncompressed position (DDMM.mmN/S).
    /// </summary>
    /// <param name="info">The APRS info field string.</param>
    /// <param name="pos">The starting position in the info string.</param>
    /// <returns>True if the position looks like an uncompressed position, false otherwise.</returns>
    private static bool LooksLikeUncompressedPosition(string info, int pos)
    {
        if (info.Length - pos < 8 || !char.IsDigit(info[pos]) || !char.IsDigit(info[pos + 1]))
        {
            return false;
        }

        int limit = Math.Min(info.Length, pos + 12);
        for (int i = pos + 4; i < limit; i++)
        {
            if (info[i] is not ('N' or 'S'))
            {
                continue;
            }

            for (int j = pos + 2; j < i; j++)
            {
                if (info[j] == '.')
                {
                    return true;
                }
            }

            return false;
        }

        return false;
    }

    /// <summary>
    /// Checks if the character is a valid compressed overlay character (0-9, A-Z, a-j).
    /// </summary>
    /// <param name="c">The character to check.</param>
    /// <returns>True if the character is a valid compressed overlay character, false otherwise.</returns>
    private static bool IsCompressedOverlayChar(char c) =>
        c is (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'j');

    /// <summary>
    /// Parses an APRS object position packet from the info field string.
    /// </summary>
    /// <param name="info">The APRS info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="destination">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns></returns>
    private static AprsPacket ParseObjectPosition(string info, AprsAddress source, AprsAddress destination, IReadOnlyList<Callsign> path)
    {
        // Object format: ;objectnam*DDHHMMz<position> (or '_' for a killed object).
        if (info.Length < 19 || (info[10] != '*' && info[10] != '_'))
        {
            return AsUnknown(info, source, destination, [.. path]);
        }

        string name = info.AsSpan(1, 9).TrimEnd().ToString();
        bool isLive = info[10] == '*';
        string? rawTimestamp = info.Length >= 18 ? info.AsSpan(11, 7).ToString() : null;

        string positionInfo = "@" + info[11..];
        AprsPacket packet = ParsePosition(positionInfo, source, destination, path, hasTimestamp: true);

        return packet is PositionPacket pos
            ? new ObjectPacket
            {
                Source = source,
                Destination = destination,
                Path = path,
                Raw = info,
                Name = name,
                IsLive = isLive,
                RawTimestamp = rawTimestamp,
                Location = pos.Location,
                Symbol = pos.Symbol,
                Comment = pos.Comment,
                Course = pos.Course,
                Speed = pos.Speed,
                Altitude = pos.Altitude,
                Precision = pos.Precision
            }
            : packet;
    }

    /// <summary>
    /// Parses an APRS item packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="destination">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed APRS item packet.</returns>
    private static AprsPacket ParseItem(string info, AprsAddress source, AprsAddress destination, IReadOnlyList<Callsign> path)
    {
        // Item format: )name(3-9)!<position> (or '_' for a killed item).
        int flagIndex = -1;
        for (int i = 1; i < info.Length; i++)
        {
            if (info[i] is '!' or '_')
            {
                flagIndex = i;
                break;
            }
        }

        int nameLength = flagIndex - 1;
        if (nameLength < 3 || nameLength > 9 || flagIndex + 1 >= info.Length)
        {
            return AsUnknown(info, source, destination, [.. path]);
        }

        string name = info.AsSpan(1, nameLength).ToString();
        bool isLive = info[flagIndex] == '!';

        string positionInfo = "!" + info[(flagIndex + 1)..];
        AprsPacket packet = ParsePosition(positionInfo, source, destination, path, hasTimestamp: false);

        return packet is PositionPacket pos
            ? new ItemPacket
            {
                Source = source,
                Destination = destination,
                Path = path,
                Raw = info,
                Name = name,
                IsLive = isLive,
                Location = pos.Location,
                Symbol = pos.Symbol,
                Comment = pos.Comment,
                Course = pos.Course,
                Speed = pos.Speed,
                Altitude = pos.Altitude,
                Precision = pos.Precision
            }
            : packet;
    }

    /// <summary>
    /// Parses an APRS third-party traffic packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="destination">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed third-party packet.</returns>
    private static ThirdPartyPacket ParseThirdParty(string info, AprsAddress source, AprsAddress destination, IReadOnlyList<Callsign> path) => new()
    {
        Source = source,
        Destination = destination,
        Path = path,
        Raw = info,
        Encapsulated = info.Length > 1 ? info[1..] : string.Empty
    };

    /// <summary>
    /// Parses an APRS query packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="destination">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed query packet.</returns>
    private static QueryPacket ParseQuery(string info, AprsAddress source, AprsAddress destination, IReadOnlyList<Callsign> path) => new()
    {
        Source = source,
        Destination = destination,
        Path = path,
        Raw = info,
        Query = info.Length > 1 ? info[1..] : string.Empty
    };

    /// <summary>
    /// Parses a raw GPS/NMEA packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="destination">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed raw GPS packet.</returns>
    private static RawGpsPacket ParseRawGps(string info, AprsAddress source, AprsAddress destination, IReadOnlyList<Callsign> path) => new()
    {
        Source = source,
        Destination = destination,
        Path = path,
        Raw = info,
        Sentence = info.Length > 1 ? info[1..] : string.Empty
    };

    private static bool TryParseLatitude(ReadOnlySpan<char> segment, out double latitude, out int precision)
    {
        latitude = 0;
        precision = 0;

        // Format: DDMM.mmX
        if (segment.Length < 7) { return false; }

        // Degrees: 2 chars
        if (!int.TryParse(segment[..2], NumberStyles.None, CultureInfo.InvariantCulture, out int deg) ||
            deg < 0 || deg > 90)
        {
            return false;
        }

        // Minutes: 2 chars
        if (!int.TryParse(segment.Slice(2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int min) ||
            min < 0 || min >= 60)
        {
            return false;
        }

        // Decimal point expected at position 4
        if (segment[4] != '.') { return false; }

        // Decimal minutes digits (until the direction char)
        int decEnd = 5;
        while (decEnd < segment.Length && char.IsDigit(segment[decEnd]))
        {
            decEnd++;
        }

        precision = decEnd - 5;
        if (precision == 0) { return false; }

        ReadOnlySpan<char> decimalPart = segment[5..decEnd];
        if (!int.TryParse(decimalPart, NumberStyles.None, CultureInfo.InvariantCulture, out int decValue))
        {
            return false;
        }

        if (deg == 90 && (min != 0 || decValue != 0))
        {
            return false;
        }

        // Direction: last char
        char dir = segment[^1];
        if (dir is not 'N' and not 'S') { return false; }

        double minuteDec = min + decValue / Math.Pow(10, precision);
        latitude = deg + minuteDec / 60.0;
        if (dir == 'S') { latitude = -latitude; }

        return true;
    }

    /// <summary>
    /// Tries to parse a longitude from the given segment.
    /// </summary>
    /// <param name="segment">The segment to parse.</param>
    /// <param name="longitude">The parsed longitude.</param>
    /// <param name="precision">The precision of the parsed longitude.</param>
    /// <returns>True if the longitude was parsed successfully, false otherwise.</returns>
    private static bool TryParseLongitude(ReadOnlySpan<char> segment, out double longitude, out int precision)
    {
        longitude = 0;
        precision = 0;

        // Format: DDDMM.mmY
        if (segment.Length < 8) { return false; }

        // Degrees: 3 chars
        if (!int.TryParse(segment[..3], NumberStyles.None, CultureInfo.InvariantCulture, out int deg) ||
            deg < 0 || deg > 180)
        {
            return false;
        }

        // Minutes: 2 chars
        if (!int.TryParse(segment.Slice(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int min) ||
            min < 0 || min >= 60)
        {
            return false;
        }

        // Decimal point expected at position 5
        if (segment[5] != '.') { return false; }

        // Decimal minutes digits (until the direction char)
        int decEnd = 6;
        while (decEnd < segment.Length && char.IsDigit(segment[decEnd]))
        {
            decEnd++;
        }

        precision = decEnd - 6;
        if (precision == 0) { return false; }

        ReadOnlySpan<char> decimalPart = segment[6..decEnd];
        if (!int.TryParse(decimalPart, NumberStyles.None, CultureInfo.InvariantCulture, out int decValue))
        {
            return false;
        }

        if (deg == 180 && (min != 0 || decValue != 0))
        {
            return false;
        }

        // Direction: last char
        char dir = segment[^1];
        if (dir is not 'E' and not 'W') { return false; }

        double minuteDec = min + decValue / Math.Pow(10, precision);
        longitude = deg + minuteDec / 60.0;
        if (dir == 'W') { longitude = -longitude; }

        return true;
    }

    /// <summary>
    /// Tries to decode a base91-encoded value from the given character span.
    /// </summary>
    /// <param name="chars">The character span to decode.</param>
    /// <param name="value">The decoded value.</param>
    /// <returns>True if the value was decoded successfully, false otherwise.</returns>
    private static bool TryDecodeBase91(ReadOnlySpan<char> chars, out int value)
    {
        value = 0;
        foreach (char c in chars)
        {
            if (c is < '!' or > '|')
            {
                value = 0;
                return false;
            }

            value = value * 91 + (c - 33);
        }

        return true;
    }

    /// <summary>
    /// Parses an APRS message packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="dest">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed APRS message packet.</returns>
    private static AprsPacket ParseMessage(string info, AprsAddress source, AprsAddress dest, IReadOnlyList<Callsign> path)
    {
        // Format: :ADDRESSEE :message text{msgid}
        // ACK format: :ADDRESSEE :ack{msgid}
        // REJ format: :ADDRESSEE :rej{msgid}
        string addresseeStr = "APRS";
        int addrEnd = info.IndexOf(':', 1);

        if (addrEnd > 1)
        {
            int addrLength = Math.Min(9, addrEnd - 1);
            addresseeStr = info.AsSpan(1, addrLength).TrimEnd().ToString();
        }

        if (string.IsNullOrEmpty(addresseeStr))
        {
            addresseeStr = "APRS";
        }

        // Bulletins are broadcast messages addressed to a BLN-prefixed name
        // (e.g. BLN0SPCL). Capture the raw addressee before parsing.
        string bulletinName = addresseeStr;
        bool isBulletin = addresseeStr.StartsWith("BLN", StringComparison.OrdinalIgnoreCase);

        // The addressee is arbitrary 9-character text per the APRS spec (e.g.
        // "EMAIL", "APRS2SOTA", bulletin names, third-party IDs).
        // Use AprsAddress which is more lenient than Callsign.
        AprsAddress addressee;
        if (AprsAddress.TryParse(addresseeStr, out AprsAddress parsedAddressee))
        {
            addressee = parsedAddressee;
        }
        else
        {
            addressee = new AprsAddress("APRS");
        }

        int textStart = addrEnd >= 0 ? addrEnd + 1 : info.Length;
        string text = textStart < info.Length ? info[textStart..] : string.Empty;

        // Check for ACK format: ack{msgid} or ackN
        if (text.StartsWith("ack", StringComparison.OrdinalIgnoreCase))
        {
            string ackNumStr = text[3..];
            if (ackNumStr.StartsWith('{') && ackNumStr.EndsWith('}') && ackNumStr.Length > 2)
            {
                ackNumStr = ackNumStr[1..^1];
            }

            if (int.TryParse(ackNumStr, NumberStyles.None, CultureInfo.InvariantCulture, out int ackNum))
            {
                return new MessageAckPacket
                {
                    Source = source,
                    Destination = dest,
                    Path = path,
                    Raw = info,
                    Addressee = addressee,
                    MessageNumber = ackNum
                };
            }
        }

        // Check for REJ format: rej{msgid} or rejN
        if (text.StartsWith("rej", StringComparison.OrdinalIgnoreCase))
        {
            string rejNumStr = text[3..];
            if (rejNumStr.StartsWith('{') && rejNumStr.EndsWith('}') && rejNumStr.Length > 2)
            {
                rejNumStr = rejNumStr[1..^1];
            }

            if (int.TryParse(rejNumStr, NumberStyles.None, CultureInfo.InvariantCulture, out int rejNum))
            {
                return new MessageRejPacket
                {
                    Source = source,
                    Destination = dest,
                    Path = path,
                    Raw = info,
                    Addressee = addressee,
                    MessageNumber = rejNum
                };
            }
        }

        int? msgNumber = null;
        if (text.Length > 0)
        {
            int braceStart = text.LastIndexOf('{');
            if (braceStart >= 0 && braceStart <= text.Length - 2 && text[^1] == '}')
            {
                ReadOnlySpan<char> suffix = text.AsSpan(braceStart + 1, text.Length - braceStart - 2);
                if (int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                {
                    msgNumber = number;
                    text = text[..braceStart];
                }
            }

            // Check ack format: ...}{n}
            if (msgNumber is null && text.EndsWith('}'))
            {
                int braceOpen = text.LastIndexOf('{');
                if (braceOpen > 0 && braceOpen < text.Length - 2 && text[braceOpen - 1] == '}')
                {
                    ReadOnlySpan<char> ackNumber = text.AsSpan(braceOpen + 1, text.Length - braceOpen - 2);
                    if (int.TryParse(ackNumber, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                    {
                        msgNumber = number;
                        text = text[..(braceOpen - 1)];
                    }
                }
            }
        }

        if (isBulletin)
        {
            return new BulletinPacket
            {
                Source = source,
                Destination = dest,
                Path = path,
                Raw = info,
                Name = bulletinName,
                Text = text,
                MessageNumber = msgNumber
            };
        }

        return new MessagePacket
        {
            Source = source,
            Destination = dest,
            Path = path,
            Raw = info,
            Addressee = addressee,
            Text = text,
            MessageNumber = msgNumber
        };
    }

    /// <summary>
    /// Parses an APRS status packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="dest">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed APRS status packet.</returns>
    private static StatusPacket ParseStatus(string info, AprsAddress source, AprsAddress dest, IReadOnlyList<Callsign> path)
    {
        string text = info.Length > 1 ? info[1..] : string.Empty;

        return new StatusPacket
        {
            Source = source,
            Destination = dest,
            Path = path,
            Raw = info,
            Text = text
        };
    }

    /// <summary>
    /// Parses an APRS weather packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="dest">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed APRS weather packet.</returns>
    private static WeatherPacket ParseWeather(string info, AprsAddress source, AprsAddress dest, IReadOnlyList<Callsign> path)
    {
        WeatherPacket w = new()
        {
            Source = source,
            Destination = dest,
            Path = path,
            Raw = info
        };

        if (info.Length < 2)
        {
            return w;
        }

        ReadOnlySpan<char> data = info.AsSpan(1);

        int idx = 0;
        while (idx < data.Length)
        {
            char fieldId = data[idx];
            idx++;

            if (idx >= data.Length || !char.IsDigit(data[idx]))
            {
                continue;
            }

            int numStart = idx;
            while (idx < data.Length && (char.IsDigit(data[idx]) || data[idx] == '.'))
            {
                idx++;
            }

            ReadOnlySpan<char> numStr = data[numStart..idx];
            if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                w = ApplyWeatherField(w, fieldId, value);
            }
        }

        return w;
    }

    /// <summary>
    /// Applies a weather field value to the given WeatherPacket based on the field identifier.
    /// </summary>
    /// <param name="w">The WeatherPacket to apply the field to.</param>
    /// <param name="fieldId">The identifier of the weather field.</param>
    /// <param name="value">The value of the weather field.</param>
    /// <returns>The updated WeatherPacket.</returns>
    private static WeatherPacket ApplyWeatherField(WeatherPacket w, char fieldId, double value) => fieldId switch
    {
        'c' => w with { WindDirection = value },
        's' => w with { WindSpeed = value },
        'g' => w with { WindGust = value },
        // Per the APRS weather spec, values above 500 encode sub-zero
        // temperatures as 1000 - abs(temp): t995 means -5 °F.
        't' => w with { Temperature = value > 500 ? value - 1000 : value },
        'h' => w with { Humidity = value },
        // Barometric pressure arrives in tenths of millibars.
        'b' => w with { Pressure = value / 10 },
        // Rain arrives in hundredths of an inch.
        'r' => w with { Rain1h = value / 100 },
        'p' => w with { Rain24h = value / 100 },
        _ => w
    };

    /// <summary>
    /// Parses an APRS MIC-E packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="dest">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed APRS MIC-E packet.</returns>
    private static AprsPacket ParseMicE(string info, AprsAddress source, AprsAddress dest, IReadOnlyList<Callsign> path)
    {
        // MIC-E format: '`<longitude><speed/course><symbol table><symbol code><altitude?>
        // or '<longitude><speed/course><symbol table><symbol code><altitude?>
        // Latitude is encoded in the destination address

        if (info.Length < 9)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        // Decode latitude from destination address
        if (!TryDecodeMicELatitude(dest.Base, out double latitude, out _, out int offset))
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        int pos = 1; // Skip data type indicator (' or `)

        // Decode longitude (3 bytes)
        if (pos + 3 > info.Length)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        int lonDeg = info[pos] - 28 + offset;
        if (lonDeg is >= 180 and <= 189)
        {
            lonDeg -= 80;
        }
        else if (lonDeg is >= 190 and <= 199)
        {
            lonDeg -= 190;
        }

        // Validate longitude degree is in valid range
        if (lonDeg is < 0 or >= 180)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        int lonMin = info[pos + 1] - 28;
        if (lonMin >= 60)
        {
            lonMin -= 60;
        }

        int lonHundredths = info[pos + 2] - 28;
        pos += 3;

        double longitude = lonDeg + (lonMin + lonHundredths / 100.0) / 60.0;

        // Determine if longitude is West (E/W flag is the 6th destination
        // character, index 5 — not the N/S flag at index 3).
        bool isWest = (dest.Base[5] >= 'P');
        if (isWest)
        {
            longitude = -longitude;
        }

        // Decode speed and course (3 bytes)
        if (pos + 3 > info.Length)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        int sp = info[pos] - 28;
        int dc = info[pos + 1] - 28;
        int se = info[pos + 2] - 28;
        pos += 3;

        double? speed = null;
        double? course = null;

        int speedVal = (sp * 10) + (dc / 10);
        if (speedVal >= 800)
        {
            speedVal -= 800; // the wire wraps speed at 800 knots
        }

        if (speedVal is >= 0 and <= 799)
        {
            speed = speedVal; // knots on the wire; Speed is stored in knots (matches compressed path)
        }

        int courseVal = ((dc % 10) * 100) + se;
        if (courseVal >= 400)
        {
            courseVal -= 400; // the wire wraps course every 400 degrees
        }

        if (courseVal is >= 0 and <= 360)
        {
            course = courseVal == 0 ? 360 : courseVal;
        }

        // Symbol table and code
        if (pos + 2 > info.Length)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        // Mic-E reverses the usual order: the symbol code comes first, then the
        // symbol table identifier.
        char symbolCodeChar = info[pos];
        char symbolTableChar = info[pos + 1];
        pos += 2;

        SymbolTable symbolTable = symbolTableChar == '/' ? SymbolTable.Primary : SymbolTable.Alternate;
        SymbolCode symbolCode = symbolCodeChar.ToSymbolCode();

        // Optional altitude and comment
        string? comment = null;
        double? altitude = null;

        if (pos < info.Length)
        {
            comment = info[pos..].TrimEnd('\r', '\n');

            if (TryParseMicEAltitude(comment, out double altitudeFeet, out int consumed))
            {
                altitude = altitudeFeet;
                comment = comment[consumed..];
            }

            if (comment.Length == 0)
            {
                comment = null;
            }
        }

        return new PositionPacket
        {
            Source = source,
            Destination = dest,
            Path = path,
            Raw = info,
            Location = new Geo.Coordinate(latitude, longitude),
            Symbol = new Symbol(symbolTable, symbolCode, null),
            Comment = comment,
            Precision = 2, // MIC-E provides ~2 decimal places
            Course = course,
            Speed = speed,
            Altitude = altitude,
            Timestamp = null
        };
    }

    /// <summary>
    /// Tries to decode the MIC-E latitude from the destination address.
    /// </summary>
    /// <param name="destAddress">The destination address.</param>
    /// <param name="latitude">The decoded latitude.</param>
    /// <param name="isNorth">Indicates if the latitude is north.</param>
    /// <param name="offset">The longitude offset.</param>
    /// <returns>True if the latitude was successfully decoded, otherwise false.</returns>
    private static bool TryDecodeMicELatitude(string destAddress, out double latitude, out bool isNorth, out int offset)
    {
        latitude = 0;
        isNorth = true;
        offset = 0;

        if (destAddress.Length < 6)
        {
            return false;
        }

        // MIC-E latitude encoding in destination address (6 characters)
        // Each character encodes a digit and metadata bits
        int[] digits = new int[6];

        for (int i = 0; i < 6; i++)
        {
            char c = destAddress[i];

            if (c is >= '0' and <= '9')
            {
                digits[i] = c - '0';
            }
            else if (c is >= 'A' and <= 'J')
            {
                digits[i] = c - 'A';
            }
            else if (c is >= 'P' and <= 'Y')
            {
                digits[i] = c - 'P';
            }
            else if (c is 'K' or 'L' or 'Z')
            {
                digits[i] = 0; // Space
            }
            else
            {
                return false;
            }
        }

        // Extract metadata from character ranges
        // Character 4 (index 3) determines N/S: 'P'-'Z' is north, '0'-'9' and
        // 'L' are south.
        isNorth = destAddress[3] >= 'P';

        // Character 5 (index 4) determines longitude offset
        offset = (destAddress[4] >= 'P') ? 100 : 0;

        // Build latitude: DD MM.HH
        int degrees = digits[0] * 10 + digits[1];
        int minutes = digits[2] * 10 + digits[3];
        int hundredths = digits[4] * 10 + digits[5];

        if (degrees > 90 || minutes >= 60 || hundredths >= 100)
        {
            return false;
        }

        latitude = degrees + (minutes + hundredths / 100.0) / 60.0;

        if (!isNorth)
        {
            latitude = -latitude;
        }

        return true;
    }

    /// <summary>
    /// Tries to read the optional Mic-E altitude field at the start of a comment:
    /// three base-91 digits (meters above an offset of 10000) terminated by '}',
    /// optionally preceded by a one-character radio identifier such as the ']' a
    /// Kenwood TM-D700 sends.
    /// </summary>
    /// <param name="text">The text that follows the symbol.</param>
    /// <param name="feet">The decoded altitude in feet.</param>
    /// <param name="consumed">The number of characters the field occupies.</param>
    /// <returns>True if an altitude field was present and decoded.</returns>
    private static bool TryParseMicEAltitude(string text, out double feet, out int consumed)
    {
        feet = 0;
        consumed = 0;

        int start = text.Length > 0 && text[0] == ']' ? 1 : 0;
        if (text.Length < start + 4 || text[start + 3] != '}')
        {
            return false;
        }

        if (!TryDecodeBase91(text.AsSpan(start, 3), out int metersPlusOffset))
        {
            return false;
        }

        feet = AprsUnits.MetersToFeet(metersPlusOffset - 10000);
        consumed = start + 4;
        return true;
    }

    /// <summary>
    /// Parses an APRS capabilities packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="dest">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed APRS capabilities packet.</returns>
    private static CapabilitiesPacket ParseCapabilities(string info, AprsAddress source, AprsAddress dest, IReadOnlyList<Callsign> path)
    {
        string text = info.Length > 1 ? info[1..] : string.Empty;

        return new CapabilitiesPacket
        {
            Source = source,
            Destination = dest,
            Path = path,
            Raw = info,
            Text = text
        };
    }

    /// <summary>
    /// Parses an APRS telemetry packet from the info field string.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="dest">The destination station address.</param>
    /// <param name="path">The path of the packet.</param>
    /// <returns>The parsed APRS telemetry packet.</returns>
    private static AprsPacket ParseTelemetry(string info, AprsAddress source, AprsAddress dest, IReadOnlyList<Callsign> path)
    {
        // Format: T#nnn,v1,v2,v3,v4,v5,bbbbbbbb
        if (info.Length < 3)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        string[] parts = info[2..].Split(',');
        if (parts.Length < 1)
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int seqNum))
        {
            return AsUnknown(info, source, dest, [.. path]);
        }

        // Channels are positional: an empty slot means the station did not
        // report that channel, and dropping it would shift every later value
        // into the wrong channel.
        List<double?> analogValues = [];
        for (int i = 1; i < Math.Min(parts.Length, 6); i++)
        {
            if (double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                analogValues.Add(value);
            }
            else
            {
                analogValues.Add(null);
            }
        }

        byte? digitalValue = null;
        if (parts.Length > 6 && parts[6].Length > 0)
        {
            // Digital value is 8 bits, usually represented as binary string or hex
            if (parts[6].Length == 8 && parts[6].All(c => c is '0' or '1'))
            {
                digitalValue = Convert.ToByte(parts[6], 2);
            }
        }

        return new TelemetryPacket
        {
            Source = source,
            Destination = dest,
            Path = path,
            Raw = info,
            SequenceNumber = seqNum,
            AnalogValues = analogValues,
            DigitalValue = digitalValue
        };
    }

    /// <summary>
    /// Creates an UnknownPacket with the given info, source, destination, and path.
    /// </summary>
    /// <param name="info">The info field string.</param>
    /// <param name="source">The source station address.</param>
    /// <param name="dest">The destination station address.</param>
    /// <param name="path">The digipeater path.</param>
    /// <returns>The created UnknownPacket.</returns>
    private static UnknownPacket AsUnknown(string info, AprsAddress source, AprsAddress dest, Callsign[] path) => new()
    {
        Source = source,
        Destination = dest,
        Path = path,
        Raw = info
    };
}
