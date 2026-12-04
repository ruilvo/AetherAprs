// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Modems.Afsk;

namespace AetherAprs.Modems.Fx25;

/// <summary>
/// Unwraps an FX.25 block into the AX.25 frame it protects (ADR-0013).
/// </summary>
/// <remarks>
/// One FX.25 block is, in order: the 64-bit correlation tag, the data part, and the
/// Reed–Solomon parity. The data part is itself an HDLC envelope — a leading flag, the
/// bit-stuffed AX.25 frame with its FCS, a trailing flag, and flag padding — which is why
/// the AX.25 frame's own FCS survives as an independent check after correction.
///
/// Nothing here returns a frame it is not sure of. The Reed–Solomon decoder refuses an
/// uncorrectable block, and the recovered AX.25 frame must still pass its own FCS, so a
/// corrupt frame that passes FCS needs two independent coincidences rather than one.
///
/// The decoder is pure and synchronous: bytes in, bytes or nothing out, no logging
/// (ADR-0013 rules 5 and 6).
/// </remarks>
public static class Fx25Decoder
{
    /// <summary>The HDLC flag octet that delimits the envelope inside the data part.</summary>
    private const byte FlagOctet = 0x7E;

    /// <summary>
    /// The smallest AX.25 frame the unwrapper will hand back: two 7-byte addresses, a
    /// control byte and the two FCS bytes.
    /// </summary>
    private const int MinimumFrameBytes = 17;

    /// <summary>
    /// Tries to unwrap a whole FX.25 block, correlation tag included.
    /// </summary>
    /// <param name="data">
    /// The block as it arrived: the tag followed by the data part and the parity. Longer
    /// data is accepted and its tail ignored, so a receiver may hand over a whole buffered
    /// frame.
    /// </param>
    /// <param name="payload">
    /// Receives the AX.25 frame with its FCS stripped, exactly as
    /// <see cref="HdlcDeframer.Feed"/> returns one. Empty when the method returns false.
    /// </param>
    /// <param name="correctedBytes">
    /// Receives how many bytes forward error correction repaired; zero for a clean block,
    /// and zero whenever the method returns false.
    /// </param>
    /// <returns>
    /// True only when a supported tag matched and the block verified end to end.
    /// </returns>
    public static bool TryUnwrap(ReadOnlySpan<byte> data, out ReadOnlySpan<byte> payload, out int correctedBytes)
    {
        payload = default;
        correctedBytes = 0;

        if (!Fx25CorrelationTag.TryMatch(data, out Fx25CorrelationTag tag))
        {
            return false;
        }

        ReadOnlySpan<byte> block = data[Fx25CorrelationTag.TagLength..];
        if (block.Length < tag.PayloadBytes + tag.ParityBytes)
        {
            return false;
        }

        ReedSolomonCodec codec = ReedSolomonCodec.For(tag.BlockSize);
        byte[] correctedBlock = new byte[codec.BlockLength];
        if (!codec.TryDecode(block[..codec.BlockLength], correctedBlock, out int repaired))
        {
            return false;
        }

        if (!TryUnstuff(correctedBlock.AsSpan(0, codec.PayloadBytes), out byte[] frame))
        {
            return false;
        }

        // The AX.25 FCS is inside the RS-protected data, so a repaired block still has to
        // prove it is the frame it claims to be. Without this a self-consistent but wrong
        // correction would be handed to the parser as truth.
        if (frame.Length < MinimumFrameBytes || !HdlcFramer.IsFcsValid(frame))
        {
            return false;
        }

        correctedBytes = repaired;
        payload = frame.AsSpan(0, frame.Length - 2);
        return true;
    }

    /// <summary>
    /// Removes the HDLC envelope from an FX.25 data part: leading flags, bit stuffing and
    /// the trailing flag.
    /// </summary>
    /// <param name="data">The data part, flags and stuffing still present.</param>
    /// <param name="frame">Receives the frame, FCS still present.</param>
    /// <returns>False when the part is not a well-formed HDLC envelope.</returns>
    private static bool TryUnstuff(ReadOnlySpan<byte> data, out byte[] frame)
    {
        frame = [];

        int start = 0;
        while (start < data.Length && data[start] == FlagOctet)
        {
            start++;
        }

        // The part must begin with a flag and carry something after it.
        if (start == 0 || start == data.Length)
        {
            return false;
        }

        byte[] output = new byte[data.Length];
        int length = 0;
        byte accumulator = 0;
        int pendingBits = 0;
        int ones = 0;

        // Every data bit is committed to the accumulator. The flag's own leading zero and
        // six ones also enter it, so when a flag is recognised the partial byte they left
        // behind is discarded: the frame before them is a whole number of bytes.
        for (int index = start; index < data.Length; index++)
        {
            byte value = data[index];
            for (int bit = 0; bit < 8; bit++)
            {
                bool set = ((value >> bit) & 1) != 0;

                if (set)
                {
                    ones++;
                    if (ones >= 7)
                    {
                        // Seven ones is an abort sequence, never data.
                        return false;
                    }
                }
                else if (ones == 6)
                {
                    // Six ones and this zero are a flag: the frame is complete. The bits
                    // the flag contributed (its leading zero and six ones) are not part of
                    // it, so the accumulator must hold exactly seven of them.
                    if (pendingBits != 7 || length < MinimumFrameBytes)
                    {
                        return false;
                    }

                    frame = length == output.Length ? output : output[..length];
                    return true;
                }
                else if (ones == 5)
                {
                    // A stuffed zero after five ones: the five were data, this zero is
                    // not, so it is consumed without entering the accumulator.
                    ones = 0;
                    continue;
                }
                else
                {
                    ones = 0;
                }

                accumulator = (byte)((accumulator >> 1) | (set ? 0x80 : 0));
                pendingBits++;
                if (pendingBits == 8)
                {
                    if (length == output.Length)
                    {
                        return false;
                    }

                    output[length++] = accumulator;
                    accumulator = 0;
                    pendingBits = 0;
                }
            }
        }

        // No trailing flag: the envelope is truncated, which is not a frame.
        return false;
    }
}
