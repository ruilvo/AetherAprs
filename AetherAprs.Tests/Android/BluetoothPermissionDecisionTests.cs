// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Android.Services.Bluetooth;
using AetherAprs.Services.Platform;

using Xunit;

namespace AetherAprs.Tests.Android;

/// <summary>
/// Regression tests for the Bluetooth permission outcome: an unanswered prompt
/// must stay distinct from a denial so a connect is retried instead of being
/// reported as permanently refused, and a grant that landed late must be honoured
/// even when the prompt was reported as unanswered.
/// </summary>
public sealed class BluetoothPermissionDecisionTests
{
    [Theory]
    [InlineData(PermissionPromptResult.Granted, false)]
    [InlineData(PermissionPromptResult.Granted, true)]
    public void Classify_APromptedGrant_Proceeds(PermissionPromptResult prompt, bool granted)
    {
        Assert.Equal(
            BluetoothPermissionAction.Proceed,
            BluetoothPermissionDecision.Classify(prompt, granted));
    }

    [Fact]
    public void Classify_AGrantThatLandedAfterThePromptWasAbandoned_StillProceeds()
    {
        // The dialog can be answered as the queue's deadline expires, or the grant
        // can arrive from the system settings while the dialog is open, so the
        // reported prompt outcome is not authoritative on its own.
        Assert.Equal(
            BluetoothPermissionAction.Proceed,
            BluetoothPermissionDecision.Classify(PermissionPromptResult.Abandoned, granted: true));
    }

    [Fact]
    public void Classify_AnUnansweredPrompt_IsNotTreatedAsADenial()
    {
        Assert.Equal(
            BluetoothPermissionAction.PromptNotAnswered,
            BluetoothPermissionDecision.Classify(PermissionPromptResult.Abandoned, granted: false));
    }

    [Fact]
    public void Classify_AnAnsweredButRefusedPrompt_IsADenial()
    {
        Assert.Equal(
            BluetoothPermissionAction.Denied,
            BluetoothPermissionDecision.Classify(PermissionPromptResult.Denied, granted: false));
    }
}
