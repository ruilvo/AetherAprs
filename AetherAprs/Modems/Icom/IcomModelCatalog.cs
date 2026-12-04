// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;

namespace AetherAprs.Modems.Icom;

/// <summary>
/// The descriptor table: every Icom model this build knows, and nothing else
/// (ADR-0021).
/// </summary>
/// <remarks>
/// This is the one file allowed to name a model. Adding a radio is a row here plus a
/// test that loads it; a model the table does not hold does not resolve, because a
/// guess would put the variance this design removes straight back into the core.
/// </remarks>
public static class IcomModelCatalog
{
    private const string Ic705ModelId = "IC-705";

    /// <summary>
    /// The IC-705: the radio this milestone targets (ADR-0020).
    /// </summary>
    /// <remarks>
    /// The audio format is the radio's declared network audio format; ADR-0026 records
    /// that its real bandwidth is unverified until measured, so the mode list says what
    /// the shared modem can run on the port rather than promising the link carries it.
    /// </remarks>
    private static readonly IcomModelDescriptor Ic705 = new(
        Ic705ModelId,
        "Icom IC-705",
        0xA4,
        Hertz.From(30_000.0),
        Hertz.From(199_999_999.0),
        [ModemMode.Bell202_1200, ModemMode.Hf300, ModemMode.G3Ruh_9600],
        new IcomAudioFormat(SampleRate.FromDevice(16_000), channels: 1, bitsPerSample: 16),
        "V1",
        keepAliveMissThreshold: 3);

    /// <summary>
    /// Every descriptor this build ships, ordered so a listing is stable.
    /// </summary>
    private static readonly IReadOnlyList<IcomModelDescriptor> Descriptors = [Ic705];

    /// <summary>Gets every descriptor this build ships.</summary>
    public static IReadOnlyList<IcomModelDescriptor> All => Descriptors;

    /// <summary>
    /// Resolves a model identifier to its descriptor.
    /// </summary>
    /// <param name="modelId">The identifier the radio reports, for example <c>IC-705</c>.</param>
    /// <param name="descriptor">The matching descriptor, or <see langword="null"/> when the model is unknown.</param>
    /// <returns>Whether the model is in the table.</returns>
    public static bool TryFind(string modelId, [NotNullWhen(true)] out IcomModelDescriptor? descriptor)
    {
        foreach (IcomModelDescriptor candidate in Descriptors)
        {
            if (string.Equals(candidate.ModelId, modelId, System.StringComparison.Ordinal))
            {
                descriptor = candidate;
                return true;
            }
        }

        descriptor = null;
        return false;
    }
}
