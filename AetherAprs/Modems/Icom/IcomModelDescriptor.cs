// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Models.Quantities;
using AetherAprs.Modems;

namespace AetherAprs.Modems.Icom;

/// <summary>
/// The audio format a model's network (or USB) link carries.
/// </summary>
/// <remarks>
/// A field on the descriptor rather than a constant in the session: the rate and the
/// sample width are exactly the facts that vary by model and firmware generation, and
/// they are what decide whether a wideband mode can traverse the link (ADR-0026).
/// </remarks>
public sealed record IcomAudioFormat
{
    /// <summary>
    /// Initializes a new audio format.
    /// </summary>
    /// <param name="sampleRate">The rate the link carries.</param>
    /// <param name="channels">The channel count the link carries.</param>
    /// <param name="bitsPerSample">The sample width the link carries.</param>
    public IcomAudioFormat(SampleRate sampleRate, int channels, int bitsPerSample)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bitsPerSample);

        SampleRate = sampleRate;
        Channels = channels;
        BitsPerSample = bitsPerSample;
    }

    /// <summary>Gets the sample rate the link carries.</summary>
    public SampleRate SampleRate { get; }

    /// <summary>Gets the channel count the link carries.</summary>
    public int Channels { get; }

    /// <summary>Gets the sample width, in bits, the link carries.</summary>
    public int BitsPerSample { get; }
}

/// <summary>
/// Everything that varies by model, expressed as data (ADR-0021).
/// </summary>
/// <remarks>
/// <para>
/// The control core asks the descriptor; it never names a model. Every
/// firmware-dependent fact — the CI-V address, the frequency range, which modes the
/// radio accepts, how its audio is framed, which protocol generation it speaks, how
/// many missed keepalives mean the link is gone — is a field here rather than an
/// <c>if</c> in the session.
/// </para>
/// <para>
/// A record with no behaviour beyond data plus small decoding hints. No virtual
/// methods and no per-model subclasses: subclassing hides the quirks in inheritance
/// chains, while fields keep them countable and reviewable.
/// </para>
/// </remarks>
public sealed record IcomModelDescriptor
{
    /// <summary>
    /// Initializes a new model descriptor.
    /// </summary>
    /// <param name="modelId">The model identifier the radio reports, for example <c>IC-705</c>.</param>
    /// <param name="displayName">The name an operator reads.</param>
    /// <param name="civAddress">The radio's default CI-V address.</param>
    /// <param name="minimumFrequency">The lowest frequency the radio tunes, in hertz.</param>
    /// <param name="maximumFrequency">The highest frequency the radio tunes, in hertz.</param>
    /// <param name="supportedModes">The modulation modes an APRS port can run on this radio.</param>
    /// <param name="audio">The audio format the link carries.</param>
    /// <param name="protocolGeneration">The network protocol generation the radio speaks.</param>
    /// <param name="keepAliveMissThreshold">
    /// How many keepalive replies may be missed before the session treats the link as
    /// gone and reconnects. A model field, not a constant: how many misses a link can
    /// absorb is a property of how the radio answers, not of the client.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="modelId"/>, <paramref name="displayName"/>,
    /// <paramref name="supportedModes"/>, <paramref name="audio"/> or
    /// <paramref name="protocolGeneration"/> is null.
    /// </exception>
    public IcomModelDescriptor(
        string modelId,
        string displayName,
        byte civAddress,
        Hertz minimumFrequency,
        Hertz maximumFrequency,
        IReadOnlyList<ModemMode> supportedModes,
        IcomAudioFormat audio,
        string protocolGeneration,
        int keepAliveMissThreshold)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(supportedModes);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentException.ThrowIfNullOrWhiteSpace(protocolGeneration);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(keepAliveMissThreshold);

        if (maximumFrequency.Value <= minimumFrequency.Value)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumFrequency),
                maximumFrequency,
                "The maximum frequency must be above the minimum.");
        }

        ModelId = modelId;
        DisplayName = displayName;
        CivAddress = civAddress;
        MinimumFrequency = minimumFrequency;
        MaximumFrequency = maximumFrequency;
        SupportedModes = supportedModes;
        Audio = audio;
        ProtocolGeneration = protocolGeneration;
        KeepAliveMissThreshold = keepAliveMissThreshold;
    }

    /// <summary>Gets the model identifier the radio reports.</summary>
    public string ModelId { get; }

    /// <summary>Gets the name an operator reads.</summary>
    public string DisplayName { get; }

    /// <summary>Gets the radio's default CI-V address.</summary>
    public byte CivAddress { get; }

    /// <summary>Gets the lowest frequency the radio tunes.</summary>
    public Hertz MinimumFrequency { get; }

    /// <summary>Gets the highest frequency the radio tunes.</summary>
    public Hertz MaximumFrequency { get; }

    /// <summary>Gets the modulation modes an APRS port can run on this radio.</summary>
    public IReadOnlyList<ModemMode> SupportedModes { get; }

    /// <summary>Gets the audio format the link carries.</summary>
    public IcomAudioFormat Audio { get; }

    /// <summary>Gets the network protocol generation the radio speaks.</summary>
    public string ProtocolGeneration { get; }

    /// <summary>Gets how many keepalive replies may be missed before the session reconnects.</summary>
    public int KeepAliveMissThreshold { get; }
}
