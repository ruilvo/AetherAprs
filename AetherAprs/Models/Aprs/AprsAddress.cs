// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Models.Aprs;

/// <summary>
/// An APRS address: the source, destination or addressee field of an APRS packet.
/// </summary>
/// <remarks>
/// <para>
/// An APRS address is usually a callsign, but it does not have to be one. The message
/// field is nine arbitrary characters, so tactical addresses such as "APRS2SOTA",
/// "EMAIL" or "NWS" are valid recipients. APRS-IS also names stations with lettered
/// and two-digit SSIDs ("4K0WHX-N0", "CS7AUX-22") and with nine characters and no
/// SSID at all ("7000TGI9"). Those are real stations with their own positions,
/// objects and history, so the model keeps the address the network wrote instead of
/// replacing it with a stand-in.
/// </para>
/// <para>
/// This type is deliberately more lenient than <see cref="Callsign"/>, which is the
/// address a radio frame can carry. <see cref="TryToCallsign"/> is the single place
/// that narrows one to the other.
/// </para>
/// </remarks>
public readonly record struct AprsAddress
{
    private const int MinimumBaseLength = 1;
    private const int MaximumAx25BaseLength = 6;
    private const int MaximumAx25Ssid = 15;

    /// <summary>
    /// Longest accepted base address: the full width of the APRS message addressee
    /// field, which is wider than the six-character callsign base.
    /// </summary>
    public const int MaximumBaseLength = 9;

    /// <summary>
    /// Longest accepted SSID text, which a network may write as letters
    /// (e.g. the <c>N0</c> of <c>4K0WHX-N0</c>).
    /// </summary>
    public const int MaximumSsidLength = 2;

    /// <summary>
    /// Longest accepted text form: a full-width base, the SSID separator and a
    /// two-character SSID.
    /// </summary>
    public const int MaximumTextLength = MaximumBaseLength + 1 + MaximumSsidLength;

    /// <summary>
    /// Gets the base address (1-9 characters, letters, digits and hyphens).
    /// </summary>
    public string Base { get; }

    /// <summary>
    /// Gets the SSID as the network wrote it, which may be numeric or not (e.g. the
    /// <c>N0</c> of <c>4K0WHX-N0</c>). Null when the address carries no SSID.
    /// </summary>
    public string? SsidText { get; }

    /// <summary>
    /// Gets the numeric SSID (0-15), or null when the address carries no SSID or a
    /// non-numeric one.
    /// </summary>
    public int? Ssid => int.TryParse(SsidText, out int ssid) ? ssid : null;

    /// <summary>
    /// Gets the address as the network carries it, e.g. <c>N0CALL-1</c>.
    /// </summary>
    public string Text => SsidText is null || Ssid == 0 ? Base : $"{Base}-{SsidText}";

    /// <summary>
    /// Gets whether <see cref="TryToCallsign"/> can express this address as the
    /// callsign a radio frame addresses.
    /// </summary>
    public bool IsAx25Representable =>
        Base.Length is >= 2 and <= MaximumAx25BaseLength
        && !Base.Contains('-')
        && (SsidText is null || (Ssid is { } ssid && ssid is >= 0 and <= MaximumAx25Ssid));

    /// <summary>
    /// Initializes a new instance of <see cref="AprsAddress"/>.
    /// </summary>
    /// <param name="addressBase">The base address (1-9 alphanumeric characters).</param>
    /// <param name="ssid">Optional SSID (0-15).</param>
    /// <exception cref="ArgumentException">Thrown if <paramref name="addressBase"/> is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="ssid"/> is out of range.</exception>
    public AprsAddress(string addressBase, int? ssid = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(addressBase);
        addressBase = addressBase.Trim().ToUpperInvariant();

        if (addressBase.Length is < MinimumBaseLength or > MaximumBaseLength)
        {
            throw new ArgumentException($"APRS address base must be 1-9 characters, got '{addressBase}'.", nameof(addressBase));
        }

        if (!HasOnlyBaseCharacters(addressBase))
        {
            throw new ArgumentException("APRS address base must contain only ASCII letters, digits, and hyphens.", nameof(addressBase));
        }

        if (ssid is < 0 or > MaximumAx25Ssid)
        {
            throw new ArgumentOutOfRangeException(nameof(ssid), ssid, "SSID must be between 0 and 15.");
        }

        Base = addressBase;
        SsidText = ssid?.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private AprsAddress(string addressBase, string? ssidText)
    {
        Base = addressBase;
        SsidText = ssidText;
    }

    /// <summary>
    /// Parses an APRS address as a network writes it.
    /// </summary>
    /// <param name="value">The address text, e.g. <c>N0CALL-1</c> or <c>4K0WHX-N0</c>.</param>
    /// <exception cref="ArgumentException">Thrown if the text is not an APRS address.</exception>
    public static AprsAddress Parse(string value) =>
        TryParse(value, out AprsAddress address)
            ? address
            : throw new ArgumentException($"Not an APRS address: '{value}'.", nameof(value));

    /// <summary>
    /// Tries to parse an APRS address string such as "APRS2SOTA", "N0CALL-1" or
    /// "4K0WHX-N0".
    /// </summary>
    public static bool TryParse(string? value, out AprsAddress address)
    {
        address = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        value = value.Trim().ToUpperInvariant();
        string addressBase;
        string? ssidText = null;

        int dashIndex = value.IndexOf('-');
        if (dashIndex >= 0)
        {
            string ssidPart = value[(dashIndex + 1)..];
            if (ssidPart.Length <= MaximumSsidLength && IsSsidText(ssidPart))
            {
                addressBase = value[..dashIndex];
                ssidText = ssidPart;
            }
            else
            {
                // Bases may contain hyphens, so a suffix that is not an SSID stays
                // part of the base ("NWS-" is one address, not "NWS" with none).
                if (!HasOnlyBaseCharacters(value))
                {
                    return false;
                }

                address = new AprsAddress(value, (string?)null);
                return true;
            }
        }
        else
        {
            addressBase = value;
        }

        if (addressBase.Length is < MinimumBaseLength or > MaximumBaseLength
            || !HasOnlyBaseCharacters(addressBase))
        {
            return false;
        }

        address = new AprsAddress(addressBase, ssidText);
        return true;
    }

    private static bool IsSsidText(string value)
    {
        foreach (char character in value)
        {
            if (character is not (>= 'A' and <= 'Z' or >= '0' and <= '9'))
            {
                return false;
            }
        }

        return value.Length > 0;
    }

    private static bool HasOnlyBaseCharacters(string value)
    {
        foreach (char character in value)
        {
            if (!IsBaseCharacter(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsBaseCharacter(char character) =>
        character is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-';

    /// <summary>
    /// Creates an AprsAddress from a Callsign.
    /// </summary>
    public static AprsAddress FromCallsign(Callsign callsign) => new(callsign.Base, callsign.Ssid);

    /// <summary>
    /// Creates an address from the two values storage keeps: a base and an SSID
    /// where zero also stands for "no SSID".
    /// </summary>
    /// <remarks>
    /// APRS treats "N0CALL" and "N0CALL-0" as the same station, and the message
    /// addressee field cannot express the difference. A stored zero therefore
    /// restores the base-only address. Keeping zero would make the reloaded address
    /// unequal to the one the operator entered (this type distinguishes null from
    /// zero) and split a conversation into two threads.
    /// </remarks>
    public static AprsAddress FromStored(string baseAddress, int ssid) =>
        new(baseAddress, ssid == 0 ? null : ssid);

    /// <summary>
    /// Tries to convert this address to the callsign a radio frame carries. Returns
    /// false when the address is not one AX.25 can express.
    /// </summary>
    public bool TryToCallsign(out Callsign callsign)
    {
        callsign = default;

        if (!IsAx25Representable || Base.Contains('-'))
        {
            return false;
        }

        return Callsign.TryParse(Text, out callsign);
    }

    /// <summary>
    /// Widens a callsign to the address a frame would carry.
    /// </summary>
    /// <param name="callsign">The callsign to name.</param>
    public static implicit operator AprsAddress(Callsign callsign) => FromCallsign(callsign);

    /// <summary>
    /// Returns the string representation: e.g. "APRS2SOTA" or "N0CALL-1".
    /// </summary>
    /// <remarks>
    /// SSID 0 and no SSID both format as the base address alone. Use the
    /// <see cref="AprsAddress"/> value itself, not this string, as a dictionary key or
    /// identity because those two values are not equal.
    /// </remarks>
    public override string ToString() => Text;
}
