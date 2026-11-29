// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Configuration;

/// <summary>
/// The parts of a port an editor owns.
/// </summary>
/// <remarks>
/// <para>
/// Enablement is deliberately absent. It is a separate operator intent with its own
/// single-field mutation, so saving a form that was opened while a port was enabled
/// can never switch the port back off. The same applies to
/// <see cref="PortConfig.CredentialsUnavailable"/>: it is part of the edit only so a
/// credential the operator re-enters clears the marker in the published snapshot.
/// </para>
/// <para>
/// A port edit is therefore a patch, not a replacement. The configuration service
/// applies it to the snapshot it holds at the moment of the write, so an edit and a
/// toggle that interleave both survive.
/// </para>
/// </remarks>
public sealed record PortSettingsEdit
{
    /// <summary>Display name of the port.</summary>
    public required string Name { get; init; }

    /// <summary>Whether the port accepts inbound packets.</summary>
    public bool IsRx { get; init; } = true;

    /// <summary>Whether the port may transmit.</summary>
    public bool IsTx { get; init; } = true;

    /// <summary>Whether positions received on this port are drawn on the map.</summary>
    public bool ShowOnMap { get; init; } = true;

    /// <summary>Whether received packets on this port may be digipeated.</summary>
    public bool AllowDigipeat { get; init; } = true;

    /// <summary>Type-specific settings for the port.</summary>
    public IPortTypeSettings? TypeSettings { get; init; }

    /// <summary>Whether the stored credential for this port could not be restored.</summary>
    public bool CredentialsUnavailable { get; init; }

    /// <summary>
    /// Reads the editable fields of <paramref name="port"/>, so an editor can turn the
    /// snapshot it was seeded with back into a patch.
    /// </summary>
    public static PortSettingsEdit From(PortConfig port)
    {
        ArgumentNullException.ThrowIfNull(port);

        return new PortSettingsEdit
        {
            Name = port.Name,
            IsRx = port.IsRx,
            IsTx = port.IsTx,
            ShowOnMap = port.ShowOnMap,
            AllowDigipeat = port.AllowDigipeat,
            TypeSettings = port.TypeSettings,
            CredentialsUnavailable = port.CredentialsUnavailable
        };
    }

    /// <summary>
    /// Returns <paramref name="current"/> with these settings applied.
    /// </summary>
    /// <remarks>
    /// The identifier and the operator's enablement intent are taken from
    /// <paramref name="current"/>, never from the editor. The result is a fresh copy,
    /// so the caller's instance is never mutated behind its back.
    /// </remarks>
    public PortConfig ApplyTo(PortConfig current)
    {
        ArgumentNullException.ThrowIfNull(current);

        PortConfig updated = current.Clone();
        updated.Name = Name;
        updated.IsRx = IsRx;
        updated.IsTx = IsTx;
        updated.ShowOnMap = ShowOnMap;
        updated.AllowDigipeat = AllowDigipeat;
        // Copy the settings graph: the published instance must never alias the
        // editor's object, or a later edit there would silently change live config.
        updated.TypeSettings = TypeSettings?.Clone();
        updated.CredentialsUnavailable = CredentialsUnavailable;
        return updated;
    }
}
