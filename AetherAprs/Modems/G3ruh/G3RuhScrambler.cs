// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Modems.G3ruh;

/// <summary>
/// The G3RUH self-synchronising scrambler (ADR-0018): a 17-bit linear-feedback shift
/// register whose feedback is <c>x^17 + x^12 + 1</c>.
/// </summary>
/// <remarks>
/// <para>
/// The scrambler runs on the serialized HDLC bit stream, before NRZI. Its purpose is not
/// secrecy: it whitens the payload so a long run of identical bits — a payload of zero
/// octets, say — becomes a transition-rich stream the receiver's timing loop can track.
/// </para>
/// <para>
/// It is a multiplicative scrambler: the register is fed the scrambled output and the plain
/// bit is recovered by exclusive-or with two earlier scrambled bits. That is what makes the
/// receiver's <see cref="G3RuhDescrambler"/> self-synchronising, because the descrambler is
/// fed the received bits and so forgets any state it did not hear.
/// </para>
/// <para>
/// The register is one <c>uint</c>: bit 0 is the most recent scrambled bit and bit 16 the
/// seventeenth, so <see cref="Feedback"/> reads the <c>x^17</c> and <c>x^12</c> taps as bit
/// 16 and bit 11 with two shifts and an exclusive-or.
/// </para>
/// <para>
/// The descrambler is <see cref="G3RuhDescrambler"/>, not this type with a mode flag: a
/// boolean that selects behaviour is two methods (T10).
/// </para>
/// </remarks>
public sealed class G3RuhScrambler
{
    /// <summary>The number of scrambled bits the register retains.</summary>
    internal const int RegisterLength = 17;

    /// <summary>Keeps the register to the seventeen bits the polynomial names.</summary>
    internal const uint RegisterMask = (1u << RegisterLength) - 1;

    /// <summary>The <c>x^17</c> tap, the seventeenth most recent scrambled bit.</summary>
    private const int Tap17 = 16;

    /// <summary>The <c>x^12</c> tap, the twelfth most recent scrambled bit.</summary>
    private const int Tap12 = 11;

    private uint _register;

    /// <summary>
    /// Scrambles one serialized bit.
    /// </summary>
    /// <param name="bit">The plain bit, 0 or 1.</param>
    /// <returns>The scrambled bit.</returns>
    public byte Scramble(byte bit)
    {
        byte output = (byte)((bit ^ Feedback(_register)) & 1u);
        _register = ((_register << 1) | output) & RegisterMask;
        return output;
    }

    /// <summary>Returns the shift register to the all-zero state a new session starts from.</summary>
    public void Reset() => _register = 0;

    /// <summary>
    /// The feedback bit of the polynomial: the exclusive-or of the <c>x^17</c> and
    /// <c>x^12</c> taps. Both directions read it from the same scrambled-bit history.
    /// </summary>
    /// <param name="register">The scrambled-bit history, newest in bit 0.</param>
    /// <returns>The single feedback bit.</returns>
    internal static uint Feedback(uint register) =>
        ((register >> Tap17) ^ (register >> Tap12)) & 1u;
}
