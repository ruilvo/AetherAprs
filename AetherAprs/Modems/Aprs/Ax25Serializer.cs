// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Text;

using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;

namespace AetherAprs.Modems.Aprs;

/// <summary>
/// Serializes <see cref="AprsPacket"/> into AX.25 UI-frame byte arrays
/// (addresses + control + PID + info field), suitable for KISS framing.
/// </summary>
public static class Ax25Serializer
{
    private const int AddressLength = 7;
    private const byte UiControl = 0x03;
    private const byte NoLayer3Pid = 0xF0;

    /// <summary>
    /// Serializes an <see cref="AprsPacket"/> into an AX.25 UI-frame byte array.
    /// Source and destination callsigns are read from the packet itself.
    /// </summary>
    /// <param name="packet">The packet to serialize.</param>
    /// <returns>AX.25 frame bytes (without CRC, for KISS).</returns>
    public static byte[] Serialize(AprsPacket packet)
    {
        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        Callsign destination = ResolveDestination(packet);
        return BuildAx25Frame(destination, ResolveSource(packet), packet.Path, infoField);
    }

    /// <summary>
    /// Serializes an <see cref="AprsPacket"/> with explicit source and destination,
    /// overriding whatever is in the packet itself.
    /// </summary>
    /// <param name="packet">The packet to serialize.</param>
    /// <param name="source">The source callsign to use in the AX.25 header.</param>
    /// <param name="destination">The destination callsign to use in the AX.25 header.</param>
    /// <returns>AX.25 frame bytes (without CRC, for KISS).</returns>
    public static byte[] Serialize(AprsPacket packet, Callsign source, Callsign destination)
    {
        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        return BuildAx25Frame(destination, source, packet.Path, infoField);
    }

    /// <summary>
    /// Serializes an <see cref="AprsPacket"/> with explicit source, destination, and path.
    /// </summary>
    /// <param name="packet">The packet to serialize.</param>
    /// <param name="source">The source callsign to use in the AX.25 header.</param>
    /// <param name="destination">The destination callsign to use in the AX.25 header.</param>
    /// <param name="path">The digipeater path to use.</param>
    /// <returns>AX.25 frame bytes (without CRC, for KISS).</returns>
    public static byte[] Serialize(AprsPacket packet, Callsign source, Callsign destination, IReadOnlyList<Callsign> path)
    {
        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        return BuildAx25Frame(destination, source, path, infoField);
    }

    // ---------------------------------------------------------------
    // AX.25 framer
    // ---------------------------------------------------------------

    /// <summary>
    /// Resolves the source address for framing. APRS-IS names stations with addresses
    /// a frame cannot carry, so an address that is not an AX.25 callsign is refused
    /// here instead of being transmitted under a stand-in.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown if the source is not an AX.25 callsign.</exception>
    internal static Callsign ResolveSource(AprsPacket packet) =>
        packet.Source.TryToCallsign(out Callsign source)
            ? source
            : throw new ArgumentException(
                $"The source '{packet.Source}' cannot be carried in an AX.25 frame.",
                nameof(packet));

    /// <summary>
    /// Resolves the destination address for framing. Mic-E position packets encode
    /// latitude into the destination address, so their configured destination is
    /// replaced with the Mic-E-encoded one.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown if the destination is not an AX.25 callsign.</exception>
    internal static Callsign ResolveDestination(AprsPacket packet)
    {
        if (packet is PositionPacket { Format: PositionFormat.MicE } position)
        {
            return MicESerializer.EncodeDestination(position);
        }

        return packet.Destination.TryToCallsign(out Callsign destination)
            ? destination
            : throw new ArgumentException(
                $"The destination '{packet.Destination}' cannot be carried in an AX.25 frame.",
                nameof(packet));
    }

    internal static byte[] BuildAx25Frame(Callsign destination, Callsign source, IReadOnlyList<Callsign> path, string infoField)
    {
        byte[] infoBytes = Encoding.ASCII.GetBytes(infoField);
        return BuildAx25Frame(destination, source, path, infoBytes);
    }

    internal static byte[] BuildAx25Frame(Callsign destination, Callsign source, IReadOnlyList<Callsign> path, byte[] infoBytes)
    {
        List<byte> frame =
        [
            // Destination address (7 bytes)
            .. EncodeAddress(destination, isLast: false),
            // Source address (7 bytes, marked as last if no path)
            .. EncodeAddress(source, isLast: path.Count == 0),
        ];

        // Digipeater path addresses
        for (int i = 0; i < path.Count; i++)
        {
            bool isLastAddress = (i == path.Count - 1);
            frame.AddRange(EncodeAddress(path[i], isLast: isLastAddress));
        }

        // Control field: UI-frame (0x03)
        frame.Add(UiControl);

        // PID: No layer 3 (0xF0)
        frame.Add(NoLayer3Pid);

        // Info field
        frame.AddRange(infoBytes);

        return [.. frame];
    }

    internal static byte[] EncodeAddress(Callsign callsign, bool isLast)
    {
        if (string.IsNullOrEmpty(callsign.Base))
        {
            throw new ArgumentException("Callsign base must not be null or empty.", nameof(callsign));
        }

        byte[] bytes = new byte[AddressLength];

        // Pad callsign base to 6 characters with spaces
        string padded = callsign.Base.PadRight(6, ' ');

        // Each character: ASCII value left-shifted by 1
        for (int i = 0; i < 6; i++)
        {
            bytes[i] = (byte)(padded[i] << 1);
        }

        // SSID byte: bits 1-4 = SSID, bit 7 = "has been repeated" (H) flag,
        // bit 0 = 1 if last address (HDLC extension bit).
        int ssid = callsign.Ssid ?? 0;
        int hasBeenRepeated = callsign.HasBeenRepeated ? 0x80 : 0x00;
        bytes[6] = (byte)((ssid << 1) | 0x60 | hasBeenRepeated | (isLast ? 0x01 : 0x00));

        return bytes;
    }
}
