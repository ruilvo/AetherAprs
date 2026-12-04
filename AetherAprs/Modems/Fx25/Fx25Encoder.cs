// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Modems.Afsk;

namespace AetherAprs.Modems.Fx25;

/// <summary>
/// Wraps an AX.25 frame in the FX.25 envelope of a chosen block size (ADR-0014).
/// </summary>
/// <remarks>
/// One FX.25 block is, in order: the 64-bit correlation tag, the data part, and the
/// Reed–Solomon parity. The data part is an HDLC envelope — a leading flag, the bit-stuffed
/// AX.25 frame including its FCS, a trailing flag, and flag padding — which is why the
/// frame's own FCS travels inside the protected data and still verifies after correction.
///
/// The result is the block as it goes on the air: the caller still frames those bytes as
/// HDLC (flags and bit stuffing around the whole block), because the block itself is not a
/// frame. This is the mirror image of <see cref="Fx25Decoder.TryUnwrap"/>, which takes the
/// bytes off the deframer and hands back the AX.25 frame without its FCS.
/// </remarks>
public static class Fx25Encoder
{
    /// <summary>
    /// The block size this product transmits. ADR-0014 rule 3 offers one standard code:
    /// the strongest parity the format defines, at the largest payload that still fits an
    /// APRS frame in about two seconds at 1200 baud.
    /// </summary>
    public const Fx25BlockSize TransmitBlockSize = Fx25BlockSize.Data191Check64;

    /// <summary>The 0x7E flag, least-significant bit first, used to pad the data part.</summary>
    private static readonly byte[] FlagPattern = [0, 1, 1, 1, 1, 1, 1, 0];

    /// <summary>
    /// Wraps an AX.25 frame into one FX.25 block: correlation tag, HDLC data part and
    /// Reed–Solomon parity.
    /// </summary>
    /// <param name="ax25Frame">
    /// The AX.25 frame without its FCS, exactly as <see cref="Aprs.Ax25Serializer"/>
    /// produces it. The FCS is computed here because it is part of the protected data.
    /// </param>
    /// <param name="blockSize">The block geometry to transmit.</param>
    /// <returns>
    /// The block, <see cref="Fx25CorrelationTag.TagLength"/> + payload + parity bytes.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The framed frame does not fit the block's data part.
    /// </exception>
    public static byte[] Wrap(ReadOnlySpan<byte> ax25Frame, Fx25BlockSize blockSize)
    {
        ReedSolomonCodec codec = ReedSolomonCodec.For(blockSize);
        byte[] dataPart = BuildDataPart(ax25Frame, blockSize, codec.PayloadBytes);
        byte[] block = codec.Encode(dataPart);

        byte[] wrapped = new byte[Fx25CorrelationTag.TagLength + block.Length];
        Fx25CorrelationTag tag = Fx25CorrelationTag.For(blockSize);
        for (int index = 0; index < Fx25CorrelationTag.TagLength; index++)
        {
            wrapped[index] = (byte)(tag.Value >> (8 * index));
        }

        block.CopyTo(wrapped, Fx25CorrelationTag.TagLength);
        return wrapped;
    }

    /// <summary>
    /// Builds the data part: the AX.25 frame with its FCS, bit-stuffed between two flags,
    /// then padded with flag bits until the part is exactly the block's payload length.
    /// </summary>
    /// <remarks>
    /// The padding is a continuous flag stream, so it stops mid-flag to land exactly on the
    /// block size; the receiver stops reading at the first trailing flag and never sees it.
    /// </remarks>
    private static byte[] BuildDataPart(
        ReadOnlySpan<byte> ax25Frame,
        Fx25BlockSize blockSize,
        int payloadBytes)
    {
        byte[] withFcs = new byte[ax25Frame.Length + 2];
        ax25Frame.CopyTo(withFcs);
        ushort fcs = HdlcFramer.ComputeFcs(ax25Frame);
        withFcs[ax25Frame.Length] = (byte)(fcs & 0xFF);
        withFcs[ax25Frame.Length + 1] = (byte)(fcs >> 8);

        byte[] bits = HdlcFramer.Frame(withFcs);
        int capacityBits = payloadBytes * 8;
        if (bits.Length > capacityBits)
        {
            // A frame that does not fit must not be sent as a plain frame instead: the
            // operator asked for protection, and silently dropping it hides the reason the
            // message was not heard (ADR-0014 rule 7).
            throw new ArgumentException(
                $"The framed frame needs {bits.Length} bits; the {blockSize} data part carries {capacityBits}.",
                nameof(ax25Frame));
        }

        byte[] envelope = new byte[payloadBytes];
        for (int index = 0; index < bits.Length; index++)
        {
            if (bits[index] == 1)
            {
                envelope[index / 8] |= (byte)(1 << (index % 8));
            }
        }

        for (int index = bits.Length, pad = 0; index < capacityBits; index++, pad++)
        {
            if (FlagPattern[pad % FlagPattern.Length] == 1)
            {
                envelope[index / 8] |= (byte)(1 << (index % 8));
            }
        }

        return envelope;
    }
}
