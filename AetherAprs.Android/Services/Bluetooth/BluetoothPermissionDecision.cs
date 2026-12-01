// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Services.Platform;

namespace AetherAprs.Android.Services.Bluetooth;

/// <summary>What a connector should do after asking for the Bluetooth permissions.</summary>
internal enum BluetoothPermissionAction
{
    /// <summary>The permissions are held; continue connecting.</summary>
    Proceed,

    /// <summary>
    /// No answer arrived. Nothing is known about the operator's choice, so this
    /// must not be reported as a denial; asking again is allowed.
    /// </summary>
    PromptNotAnswered,

    /// <summary>The operator declined the prompt.</summary>
    Denied
}

/// <summary>
/// Classifies the outcome of a Bluetooth permission prompt. Kept free of Android
/// types so the distinction between "denied" and "no answer" can be unit-tested.
/// </summary>
/// <remarks>
/// <para>
/// The prompt result alone is not authoritative: the platform can report a
/// prompt as unanswered after the grant already landed, because the operator
/// answered as the queue's deadline expired, or granted the permission from the
/// system settings while the dialog was open. The live grant is therefore read
/// first, and only a prompt that produced no grant at all is classified further.
/// </para>
/// <para>
/// The remaining two outcomes stay apart because their consequences differ. A
/// denial is a decision the operator made and is reported as such; an unanswered
/// prompt decides nothing and may be retried.
/// </para>
/// </remarks>
internal static class BluetoothPermissionDecision
{
    /// <summary>
    /// Maps a prompt result onto the action the connector takes, preferring the
    /// live grant over the reported prompt outcome.
    /// </summary>
    /// <param name="prompt">What the permission prompt reported.</param>
    /// <param name="granted">Whether both permissions are granted right now.</param>
    public static BluetoothPermissionAction Classify(
        PermissionPromptResult prompt,
        bool granted)
    {
        if (granted || prompt == PermissionPromptResult.Granted)
        {
            return BluetoothPermissionAction.Proceed;
        }

        return prompt == PermissionPromptResult.Abandoned
            ? BluetoothPermissionAction.PromptNotAnswered
            : BluetoothPermissionAction.Denied;
    }
}
