// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AetherAprs.Modems.G3ruh;

/// <summary>
/// The G3RUH self-synchronising descrambler (ADR-0018): the receive-side mirror of
/// <see cref="G3RuhScrambler"/>, a 17-bit shift register with feedback
/// <c>x^17 + x^12 + 1</c>.
/// </summary>
/// <remarks>
/// <para>
/// The descrambler runs on the received bit stream, after NRZI decode. It is
/// self-synchronising because the register is fed the received bits and nothing else: after
/// one register length it holds only bits the receiver itself heard, so a receiver that
/// joins mid-transmission is bit-exact seventeen bits later — less than the preamble flag
/// HDLC already sends. No separate frame-sync word is needed.
/// </para>
/// <para>
/// It is a second type over <see cref="G3RuhScrambler"/>'s tap definition rather than that
/// type with a <c>bool encode</c> parameter (T10). The one asymmetry is what enters the
/// register: the scrambler stores its own output, the descrambler stores the received bit,
/// which is what makes the receiver forget state it did not hear.
/// </para>
/// </remarks>
public sealed class G3RuhDescrambler
{
    private uint _register;

    /// <summary>
    /// Descrambles one received bit.
    /// </summary>
    /// <param name="bit">The received bit, 0 or 1.</param>
    /// <returns>The recovered plain bit.</returns>
    public byte Descramble(byte bit)
    {
        byte output = (byte)((bit ^ G3RuhScrambler.Feedback(_register)) & 1u);
        _register = ((_register << 1) | bit) & G3RuhScrambler.RegisterMask;
        return output;
    }

    /// <summary>Returns the shift register to the all-zero state a new session starts from.</summary>
    public void Reset() => _register = 0;
}
