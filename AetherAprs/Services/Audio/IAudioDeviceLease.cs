// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace AetherAprs.Services.Audio;

/// <summary>
/// One port's exclusive claim on one audio device (ADR-0009). Disposing the lease
/// releases the claim; disposal is idempotent.
/// </summary>
public interface IAudioDeviceLease : IDisposable
{
    /// <summary>Gets the device this lease claims.</summary>
    AudioDeviceId Device { get; }

    /// <summary>Gets the port that claims it.</summary>
    Guid PortId { get; }
}
