// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Localization;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Messaging;
using AetherAprs.Services.Messaging;
using AetherAprs.ViewModels.Pages;
using AetherAprs.Views.Pages;

using Avalonia.Controls;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Journeys that cross a restart, so a value that lives only in memory fails
/// while one that reached the store passes.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class AppRestartJourneyTests
{
    [Fact]
    public async Task ASentConversation_SurvivesTheNextStart()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness first = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            first.TapTab("Messages");
            first.TapNamedButton(Strings.Get("NewMessage"));

            ConversationPage conversation = first.FindPage<ConversationPage>();
            Assert.True(conversation.DataContext is ConversationViewModel, "the new-message overlay must host the conversation view model");

            first.ReplaceText(first.Find<TextBox>("DestinationBox"), "K1ABC");
            first.ReplaceText(first.Find<TextBox>("MessageTextBox"), "Persisted hello");
            first.TapText(Strings.Get("Send"));
            await first.WaitForIdleAsync();

            IMessageService messages = first.Services.GetRequiredService<IMessageService>();
            Assert.Contains(
                messages.Conversations,
                thread => thread.Peer == AprsAddress.Parse("K1ABC"));

            // The next boot reads the database the first one wrote. The window of
            // the first harness is closed because a headless session tolerates one
            // active top level at a time.
            first.Window.Close();
            HeadlessUi.Settle();

            await using AppHarness second = await AppHarness.StartAsync(
                HeadlessBootData.Reuse(first.DataDirectory));

            IMessageService reloaded = second.Services.GetRequiredService<IMessageService>();
            ConversationThread? thread = reloaded.Conversations
                .FirstOrDefault(c => c.Peer == AprsAddress.Parse("K1ABC"));
            Assert.NotNull(thread);
            Assert.Contains(thread.Messages, m => m.Text == "Persisted hello" && m.IsOutbound);
        }, TestContext.Current.CancellationToken);
    }
}
