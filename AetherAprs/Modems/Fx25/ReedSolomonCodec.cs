// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Modems.Fx25;

/// <summary>
/// The Reed–Solomon forward error correction FX.25 uses: a shortened RS(255, k) code over
/// GF(2^8) with the field polynomial <c>x^8 + x^4 + x^3 + x^2 + 1</c> and generator roots
/// α¹ … α<sup>2t</sup> (ADR-0013).
/// </summary>
/// <remarks>
/// One instance describes one FX.25 block geometry (payload bytes, parity bytes) taken
/// from <see cref="Fx25CorrelationTag"/>, so the code parameters come from the tag and
/// never from configuration. Every instance shares the same field tables.
///
/// A codeword is 255 symbols. Index zero is the highest-order coefficient: the transmitted
/// payload occupies the first symbols, then come the implicit zero symbols that shorten
/// the code, then the parity. <see cref="Encode"/> returns the payload followed by the
/// parity; <see cref="TryDecode"/> reinserts the filler before correcting.
///
/// Decoding is bounded work: the block length is fixed by the tag, so a frame can never
/// make the decoder loop longer than one codeword (ADR-0013 rule 6).
/// </remarks>
public sealed class ReedSolomonCodec
{
    /// <summary>The codeword length RS(255, k) is defined over.</summary>
    private const int CodewordLength = 255;

    /// <summary>The GF(2^8) field polynomial FX.25 specifies.</summary>
    private const int FieldPolynomial = 0x11D;

    /// <summary>The multiplicative group's order, and the exponent modulus.</summary>
    private const int MultiplicativeOrder = 255;

    /// <summary>
    /// The index this table uses for "no logarithm". It is the multiplicative order, which
    /// no real exponent can reach.
    /// </summary>
    private const byte NoExponent = MultiplicativeOrder;

    private static readonly byte[] AlphaTo = BuildAlphaTo();

    private static readonly byte[] IndexOf = BuildIndexOf();

    private readonly int _payloadBytes;
    private readonly int _parityBytes;
    private readonly int _dataLength;

    /// <summary>The generator polynomial in log form, constant term first.</summary>
    private readonly byte[] _generatorLog;

    private ReedSolomonCodec(int payloadBytes, int parityBytes)
    {
        _payloadBytes = payloadBytes;
        _parityBytes = parityBytes;
        _dataLength = CodewordLength - parityBytes;
        _generatorLog = BuildGenerator(parityBytes);
    }

    /// <summary>The number of transmitted payload bytes the code protects.</summary>
    public int PayloadBytes => _payloadBytes;

    /// <summary>The number of parity bytes the code adds.</summary>
    public int ParityBytes => _parityBytes;

    /// <summary>The block length on the wire: payload plus parity.</summary>
    public int BlockLength => _payloadBytes + _parityBytes;

    /// <summary>
    /// Returns the codec for an FX.25 block size, taking the geometry from the correlation
    /// tag table so a codec can never describe a block the tags do not.
    /// </summary>
    /// <param name="blockSize">A supported FX.25 block size.</param>
    /// <returns>The codec for that geometry.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="blockSize"/> is not a supported block size.
    /// </exception>
    public static ReedSolomonCodec For(Fx25BlockSize blockSize)
    {
        Fx25CorrelationTag tag = Fx25CorrelationTag.For(blockSize);
        return new ReedSolomonCodec(tag.PayloadBytes, tag.ParityBytes);
    }

    /// <summary>
    /// Encodes a payload, returning the transmitted block: the payload, zero-padded to the
    /// block's payload length, followed by the parity.
    /// </summary>
    /// <param name="payload">
    /// The payload to protect. It may be shorter than the block's payload length; the
    /// remainder is transmitted as filler zeros.
    /// </param>
    /// <returns>Payload and parity, exactly <see cref="BlockLength"/> bytes.</returns>
    /// <exception cref="ArgumentException">
    /// The payload is longer than the block can carry.
    /// </exception>
    public byte[] Encode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > _payloadBytes)
        {
            throw new ArgumentException(
                $"The payload is {payload.Length} bytes; this block carries at most {_payloadBytes}.",
                nameof(payload));
        }

        Span<byte> remainder = stackalloc byte[_parityBytes];
        remainder.Clear();

        // The message is the payload padded with zeros up to the full RS data length; that
        // padding is what shortens the code (FX.25 places it between payload and parity).
        for (int index = 0; index < _dataLength; index++)
        {
            byte symbol = index < payload.Length ? payload[index] : (byte)0;
            DivideInPlace(remainder, symbol);
        }

        byte[] block = new byte[BlockLength];
        payload.CopyTo(block);
        remainder.CopyTo(block.AsSpan(_payloadBytes));
        return block;
    }

    /// <summary>
    /// Decodes one transmitted block, correcting up to <c>parity / 2</c> byte errors.
    /// </summary>
    /// <param name="block">The transmitted block: payload followed by parity.</param>
    /// <param name="corrected">
    /// Receives the corrected payload. It must hold at least <see cref="PayloadBytes"/>.
    /// </param>
    /// <param name="correctedBytes">
    /// Receives how many bytes were wrong and repaired; zero for a clean block. It is zero
    /// whenever the method returns false.
    /// </param>
    /// <returns>
    /// True only when the block decodes to a codeword this code's own syndrome check
    /// confirms. False whenever the error count exceeds the parity limit or the result
    /// cannot be verified — a corrupt block that happened to pass an outer FCS is worse
    /// than a dropped one, so every uncertain decode is a refusal.
    /// </returns>
    public bool TryDecode(ReadOnlySpan<byte> block, Span<byte> corrected, out int correctedBytes)
    {
        correctedBytes = 0;

        if (block.Length != BlockLength || corrected.Length < _payloadBytes)
        {
            return false;
        }

        Span<byte> codeword = stackalloc byte[CodewordLength];
        codeword.Clear();
        block[.._payloadBytes].CopyTo(codeword);
        block[_payloadBytes..].CopyTo(codeword[_dataLength..]);

        Span<byte> syndromes = stackalloc byte[_parityBytes];
        if (AreSyndromesZero(codeword, syndromes))
        {
            codeword[.._payloadBytes].CopyTo(corrected);
            return true;
        }

        Span<byte> lambda = stackalloc byte[_parityBytes + 1];
        Span<byte> scratch = stackalloc byte[_parityBytes + 1];
        int errorCount = FindErrorLocator(syndromes, lambda, scratch);
        if (errorCount <= 0 || 2 * errorCount > _parityBytes)
        {
            return false;
        }

        Span<int> positions = stackalloc int[_parityBytes / 2];
        if (!FindErrorPositions(lambda, errorCount, positions))
        {
            return false;
        }

        for (int index = 0; index < errorCount; index++)
        {
            int position = positions[index];

            // The shortened part of the code was not transmitted, so a genuine codeword
            // always has zeros there. An error located in it means the block is not a
            // codeword of this code, however plausible the correction looks.
            if (position >= _payloadBytes && position < _dataLength)
            {
                return false;
            }
        }

        Span<byte> omega = stackalloc byte[_parityBytes];
        ComputeErrorEvaluator(syndromes, lambda, omega);

        Span<byte> derivative = stackalloc byte[_parityBytes];
        ComputeDerivative(lambda, derivative);

        for (int index = 0; index < errorCount; index++)
        {
            int position = positions[index];
            byte inverse = AlphaTo[(position + 1) % MultiplicativeOrder];
            byte denominator = EvaluateAscending(derivative, inverse);
            if (denominator == 0)
            {
                return false;
            }

            byte magnitude = Divide(EvaluateAscending(omega, inverse), denominator);
            if (magnitude == 0)
            {
                return false;
            }

            codeword[position] ^= magnitude;
        }

        // Confirm the correction rather than trusting the algebra: a decoder that returns a
        // wrong codeword is worse than one that refuses.
        Span<byte> verify = stackalloc byte[_parityBytes];
        if (!AreSyndromesZero(codeword, verify))
        {
            return false;
        }

        codeword[.._payloadBytes].CopyTo(corrected);
        correctedBytes = errorCount;
        return true;
    }

    /// <summary>
    /// One step of the systematic encoder LFSR: divides the working remainder by the
    /// generator for one message symbol.
    /// </summary>
    private void DivideInPlace(Span<byte> remainder, byte symbol)
    {
        byte feedback = IndexOf[symbol ^ remainder[0]];
        if (feedback != NoExponent)
        {
            for (int index = 1; index < _parityBytes; index++)
            {
                remainder[index] ^=
                    AlphaTo[(feedback + _generatorLog[_parityBytes - index]) % MultiplicativeOrder];
            }
        }

        for (int index = 0; index < _parityBytes - 1; index++)
        {
            remainder[index] = remainder[index + 1];
        }

        remainder[_parityBytes - 1] = feedback == NoExponent
            ? (byte)0
            : AlphaTo[(feedback + _generatorLog[0]) % MultiplicativeOrder];
    }

    /// <summary>
    /// Computes the syndromes and reports whether the word is already a codeword (all
    /// syndromes zero).
    /// </summary>
    private bool AreSyndromesZero(ReadOnlySpan<byte> word, Span<byte> syndromes)
    {
        bool clean = true;
        for (int root = 1; root <= _parityBytes; root++)
        {
            byte alpha = AlphaTo[root % MultiplicativeOrder];
            byte value = 0;
            for (int index = 0; index < word.Length; index++)
            {
                value = (byte)(Multiply(value, alpha) ^ word[index]);
            }

            syndromes[root - 1] = value;
            clean &= value == 0;
        }

        return clean;
    }

    /// <summary>
    /// Berlekamp–Massey: finds the error locator polynomial in ascending coefficient order.
    /// </summary>
    /// <param name="syndromes">The syndromes, S₁ first.</param>
    /// <param name="lambda">Receives the locator, constant term first.</param>
    /// <param name="scratch">A buffer the same length as <paramref name="lambda"/>.</param>
    /// <returns>The locator's degree; -1 when the syndromes imply no valid locator.</returns>
    private int FindErrorLocator(ReadOnlySpan<byte> syndromes, Span<byte> lambda, Span<byte> scratch)
    {
        lambda.Clear();
        scratch.Clear();
        lambda[0] = 1;
        scratch[0] = 1;

        Span<byte> updated = stackalloc byte[_parityBytes + 1];

        int degree = 0;
        int shift = 1;
        byte lastDiscrepancy = 1;

        for (int round = 1; round <= _parityBytes; round++)
        {
            byte discrepancy = syndromes[round - 1];
            for (int index = 1; index <= degree; index++)
            {
                discrepancy ^= Multiply(lambda[index], syndromes[round - index - 1]);
            }

            if (discrepancy == 0)
            {
                shift++;
                continue;
            }

            byte factor = Divide(discrepancy, lastDiscrepancy);
            lambda.CopyTo(updated);

            for (int index = 0; index + shift <= _parityBytes; index++)
            {
                if (scratch[index] != 0)
                {
                    updated[index + shift] ^= Multiply(scratch[index], factor);
                }
            }

            if (2 * degree <= round - 1)
            {
                lambda.CopyTo(scratch);
                degree = round - degree;
                lastDiscrepancy = discrepancy;
                shift = 1;
            }
            else
            {
                shift++;
            }

            updated.CopyTo(lambda);
        }

        // The locator's degree is its highest non-zero coefficient, whatever the register
        // length tracked during iteration turned out to be.
        degree = _parityBytes;
        while (degree > 0 && lambda[degree] == 0)
        {
            degree--;
        }

        return degree;
    }

    /// <summary>
    /// Chien search: the codeword positions whose reciprocal location is a root of the
    /// locator.
    /// </summary>
    /// <returns>False when the number of roots does not match the locator's degree.</returns>
    private static bool FindErrorPositions(ReadOnlySpan<byte> lambda, int errorCount, Span<int> positions)
    {
        int found = 0;
        for (int exponent = 1; exponent <= MultiplicativeOrder; exponent++)
        {
            if (EvaluateAscending(lambda, AlphaTo[exponent % MultiplicativeOrder]) != 0)
            {
                continue;
            }

            if (found == errorCount)
            {
                return false;
            }

            positions[found] = exponent - 1;
            found++;
        }

        return found == errorCount;
    }

    /// <summary>
    /// Ω(x) = S(x)·Λ(x) truncated to the parity length, ascending coefficients.
    /// </summary>
    private static void ComputeErrorEvaluator(ReadOnlySpan<byte> syndromes, ReadOnlySpan<byte> lambda, Span<byte> omega)
    {
        // The locator's degree is its highest non-zero coefficient. This must be scanned
        // from the top: a locator can carry intermediate zero coefficients, and stopping at
        // the first zero would truncate the product and produce wrong magnitudes.
        int degree = lambda.Length - 1;
        while (degree > 0 && lambda[degree] == 0)
        {
            degree--;
        }

        for (int index = 0; index < omega.Length; index++)
        {
            byte sum = 0;
            for (int coefficient = 0; coefficient <= index && coefficient <= degree; coefficient++)
            {
                sum ^= Multiply(lambda[coefficient], syndromes[index - coefficient]);
            }

            omega[index] = sum;
        }
    }

    /// <summary>
    /// Λ'(x): in GF(2) every even power differentiates away.
    /// </summary>
    private static void ComputeDerivative(ReadOnlySpan<byte> lambda, Span<byte> derivative)
    {
        derivative.Clear();
        for (int index = 1; index < lambda.Length && index - 1 < derivative.Length; index++)
        {
            derivative[index - 1] = (index & 1) != 0 ? lambda[index] : (byte)0;
        }
    }

    private static byte EvaluateAscending(ReadOnlySpan<byte> polynomial, byte value)
    {
        byte result = 0;
        for (int index = polynomial.Length - 1; index >= 0; index--)
        {
            result = (byte)(Multiply(result, value) ^ polynomial[index]);
        }

        return result;
    }

    private static byte Multiply(byte left, byte right)
    {
        if (left == 0 || right == 0)
        {
            return 0;
        }

        return AlphaTo[(IndexOf[left] + IndexOf[right]) % MultiplicativeOrder];
    }

    private static byte Divide(byte dividend, byte divisor)
    {
        if (dividend == 0)
        {
            return 0;
        }

        int exponent = IndexOf[dividend] - IndexOf[divisor];
        if (exponent < 0)
        {
            exponent += MultiplicativeOrder;
        }

        return AlphaTo[exponent];
    }

    /// <summary>
    /// The exp table: entry i is α<sup>i</sup>, for i in 0 … 255.
    /// </summary>
    private static byte[] BuildAlphaTo()
    {
        byte[] alphaTo = new byte[256];
        int value = 1;
        for (int exponent = 0; exponent < MultiplicativeOrder; exponent++)
        {
            alphaTo[exponent] = (byte)value;
            value <<= 1;
            if ((value & 0x100) != 0)
            {
                value ^= FieldPolynomial;
            }

            value &= 0xFF;
        }

        alphaTo[MultiplicativeOrder] = 1;
        return alphaTo;
    }

    /// <summary>
    /// The log table: entry v is the exponent i with α<sup>i</sup> = v. Zero has no
    /// logarithm and carries <see cref="NoExponent"/>.
    /// </summary>
    private static byte[] BuildIndexOf()
    {
        byte[] indexOf = new byte[256];
        int value = 1;
        for (int exponent = 0; exponent < MultiplicativeOrder; exponent++)
        {
            indexOf[value] = (byte)exponent;
            value <<= 1;
            if ((value & 0x100) != 0)
            {
                value ^= FieldPolynomial;
            }

            value &= 0xFF;
        }

        indexOf[0] = NoExponent;
        return indexOf;
    }

    /// <summary>
    /// Builds ∏<sub>i=1..roots</sub> (x − α<sup>i</sup>) in log form, constant term first.
    /// </summary>
    private static byte[] BuildGenerator(int roots)
    {
        Span<byte> polynomial = stackalloc byte[roots + 1];
        polynomial.Clear();
        polynomial[0] = 1;

        for (int root = 1; root <= roots; root++)
        {
            for (int index = roots; index >= 1; index--)
            {
                byte higher = polynomial[index];
                byte scaled = higher == 0
                    ? (byte)0
                    : AlphaTo[(IndexOf[higher] + root) % MultiplicativeOrder];
                polynomial[index] = (byte)(polynomial[index - 1] ^ scaled);
            }

            polynomial[0] = AlphaTo[(IndexOf[polynomial[0]] + root) % MultiplicativeOrder];
        }

        byte[] log = new byte[roots + 1];
        for (int index = 0; index <= roots; index++)
        {
            log[index] = IndexOf[polynomial[index]];
        }

        return log;
    }
}
