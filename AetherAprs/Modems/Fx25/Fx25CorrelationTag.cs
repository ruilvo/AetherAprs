// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Modems.Fx25;

/// <summary>
/// One FX.25 correlation tag: the 64-bit value a frame starts with, together with the
/// block geometry that value announces (ADR-0013).
/// </summary>
/// <remarks>
/// The tag is the only thing that tells a receiver how many bytes follow and how many of
/// them are Reed–Solomon parity, so the tag and its geometry are one fact and live in one
/// table. The values are the FX.25 specification's; none is derived arithmetically,
/// because a computed tag that differs from the published one is a silent
/// interoperability failure rather than a compile error.
///
/// The tag is sent least-significant byte first, so <see cref="Matches"/> reads the first
/// eight bytes of the frame in that order.
/// </remarks>
public readonly record struct Fx25CorrelationTag
{
    /// <summary>The number of bytes a correlation tag occupies on the wire.</summary>
    public const int TagLength = 8;

    /// <summary>
    /// The largest payload any supported format carries, so a caller sizing a buffer from
    /// one constant uses this one.
    /// </summary>
    public const int MaximumPayloadBytes = 239;

    /// <summary>The largest parity count any supported format carries.</summary>
    public const int MaximumParityBytes = 64;

    /// <summary>
    /// The tag table, indexed by the correlation-tag number the specification assigns to
    /// each format. Index zero is the reserved tag and stays empty, which is why
    /// <see cref="TryMatch"/> starts at one.
    /// </summary>
    private static readonly Format[] Formats =
    [
        default,                                             // Tag_00 reserved
        new(Fx25BlockSize.Data239Check16, 0xB74DB7DF8A532F3EUL, 239, 16),
        new(Fx25BlockSize.Data128Check16, 0x26FF60A600CC8FDEUL, 128, 16),
        new(Fx25BlockSize.Data64Check16, 0xC7DC0508F3D9B09EUL, 64, 16),
        new(Fx25BlockSize.Data32Check16, 0x8F056EB4369660EEUL, 32, 16),
        new(Fx25BlockSize.Data223Check32, 0x6E260B1AC5835FAEUL, 223, 32),
        new(Fx25BlockSize.Data128Check32, 0xFF94DC634F1CFF4EUL, 128, 32),
        new(Fx25BlockSize.Data64Check32, 0x1EB7B9CDBC09C00EUL, 64, 32),
        new(Fx25BlockSize.Data32Check32, 0xDBF869BD2DBB1776UL, 32, 32),
        new(Fx25BlockSize.Data191Check64, 0x3ADB0C13DEAE2836UL, 191, 64),
        new(Fx25BlockSize.Data128Check64, 0xAB69DB6A543188D6UL, 128, 64),
        new(Fx25BlockSize.Data64Check64, 0x4A4ABEC4A724B796UL, 64, 64),
    ];

    private readonly Format _format;

    private Fx25CorrelationTag(Format format)
    {
        _format = format;
    }

    /// <summary>The 64-bit tag value, least-significant byte first on the wire.</summary>
    public ulong Value => _format.Value;

    /// <summary>The block geometry the tag announces.</summary>
    public Fx25BlockSize BlockSize => _format.BlockSize;

    /// <summary>How many bytes of the block are transmitted payload.</summary>
    public int PayloadBytes => _format.PayloadBytes;

    /// <summary>How many bytes of the block are Reed–Solomon parity.</summary>
    public int ParityBytes => _format.ParityBytes;

    /// <summary>
    /// Returns the tag that announces a block size.
    /// </summary>
    /// <param name="blockSize">A supported FX.25 block size.</param>
    /// <returns>The tag for that block size.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="blockSize"/> is not a supported block size.
    /// </exception>
    public static Fx25CorrelationTag For(Fx25BlockSize blockSize)
    {
        int index = (int)blockSize;
        if ((uint)index >= (uint)Formats.Length || Formats[index].PayloadBytes == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blockSize), blockSize, "No correlation tag is defined for this block size.");
        }

        return new Fx25CorrelationTag(Formats[index]);
    }

    /// <summary>
    /// Whether the data begins with this tag. Data shorter than a tag can never match: a
    /// truncated tag is a different 64-bit value, not a partial one.
    /// </summary>
    /// <param name="data">The bytes as they came off the deframer.</param>
    /// <returns>True when the first eight bytes are this tag, least significant first.</returns>
    public bool Matches(ReadOnlySpan<byte> data)
    {
        if (data.Length < TagLength)
        {
            return false;
        }

        ulong value = _format.Value;
        for (int index = 0; index < TagLength; index++)
        {
            if (data[index] != (byte)(value >> (8 * index)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Finds the tag a frame starts with, if it starts with one this receiver supports. An
    /// unknown or reserved tag is simply not FX.25, which is what callers act on.
    /// </summary>
    /// <param name="data">The bytes as they came off the deframer.</param>
    /// <param name="tag">The matched tag; the default tag when there is no match.</param>
    /// <returns>True when a supported tag was matched.</returns>
    public static bool TryMatch(ReadOnlySpan<byte> data, out Fx25CorrelationTag tag)
    {
        if (data.Length >= TagLength)
        {
            for (int index = 1; index < Formats.Length; index++)
            {
                Fx25CorrelationTag candidate = new(Formats[index]);
                if (candidate.Matches(data))
                {
                    tag = candidate;
                    return true;
                }
            }
        }

        tag = default;
        return false;
    }

    /// <summary>
    /// One row of the tag table. A record so the table cannot be mutated after the type is
    /// initialised, and never constructed outside this file.
    /// </summary>
    private readonly record struct Format(
        Fx25BlockSize BlockSize,
        ulong Value,
        int PayloadBytes,
        int ParityBytes);
}
