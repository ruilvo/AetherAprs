// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Tests.Modems;

/// <summary>
/// The golden payloads every receiver measurement transmits. They are synthesised for
/// the tests, not captured from the air (ADR-0029): the off-air corpus is deferred, and
/// these stand in for it until it exists.
/// </summary>
public static class SyntheticFrames
{
    /// <summary>Gets an alphanumeric payload, the smallest useful measurement.</summary>
    public static ReadOnlySpan<byte> Alphanumeric => "APRS TEST 123"u8;

    /// <summary>
    /// Gets a payload that forces HDLC byte stuffing: it contains the flag octet, the
    /// escape octet and runs of five set bits.
    /// </summary>
    public static ReadOnlySpan<byte> Stuffed => [0xFF, 0x00, 0x7E, 0x55, 0xAA, 0x7E, 0x7E];

    /// <summary>Gets a realistic APRS beacon of the length a station transmits.</summary>
    public static ReadOnlySpan<byte> Beacon =>
        "!4903.50N/07201.75W-Test /A=001234"u8;

    /// <summary>
    /// Gets a payload at the largest size an APRS information field may carry, so the
    /// measurement covers the longest frame the receiver will meet.
    /// </summary>
    public static ReadOnlySpan<byte> MaximumLength => BuildMaximumLength();

    private static byte[] BuildMaximumLength()
    {
        const int length = 256;
        byte[] payload = new byte[length];
        for (int index = 0; index < length; index++)
        {
            payload[index] = (byte)('A' + (index % 26));
        }

        return payload;
    }
}
