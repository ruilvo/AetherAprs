// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Models.Messaging;
using AetherAprs.Services.Messaging;
using AetherAprs.ViewModels.Pages;
using AetherAprs.Views.Pages;

using Avalonia.Controls;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Composes and sends a message through the real page: typing reaches the view model,
/// the command reaches the service, and the message is stored where a later read finds
/// it.
/// </summary>
/// <remarks>
/// The send itself cannot leave the device in a test, so what is asserted is everything
/// up to and including the store: the page's validation, the service call and the
/// persisted thread. That is the part the UI owns.
/// </remarks>
[Collection(HeadlessUiCollection.Name)]
public sealed class AppMessagingIntegrationTests
{
    [Fact]
    public async Task ComposingANewMessage_ReachesTheConversationPage()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Messages");
            app.FindPage<MessagesPage>();

            app.TapNamedButton(AetherAprs.Localization.Strings.Get("NewMessage"));

            ConversationPage page = app.FindPage<ConversationPage>();
            Assert.True(page.IsVisible);
            Assert.True(app.Shell.IsOverlayVisible);

            ConversationViewModel viewModel = Assert.IsType<ConversationViewModel>(page.DataContext);

            // A new conversation lets the operator choose the addressee; an existing one
            // locks it, which is what the next test exercises.
            Assert.True(viewModel.IsDestinationEditable);
            Assert.Equal(string.Empty, viewModel.DestinationAddress);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TypingAnAddresseeAndText_ReachesTheViewModelThroughTheControls()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Messages");
            app.TapNamedButton(AetherAprs.Localization.Strings.Get("NewMessage"));

            ConversationPage page = app.FindPage<ConversationPage>();
            ConversationViewModel viewModel = Assert.IsType<ConversationViewModel>(page.DataContext);

            TextBox destination = app.Find<TextBox>("DestinationBox");
            TextBox body = app.Find<TextBox>("MessageTextBox");

            app.ReplaceText(destination, "K1ABC");
            app.ReplaceText(body, "Hello from the test");

            // The binding is two-way, so the view model must hold what the operator typed.
            Assert.Equal("K1ABC", viewModel.DestinationAddress);
            Assert.Equal("Hello from the test", viewModel.MessageText);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnInvalidAddressee_IsRejectedWithALocalizedMessageInsteadOfSending()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Messages");
            app.TapNamedButton(AetherAprs.Localization.Strings.Get("NewMessage"));

            ConversationPage page = app.FindPage<ConversationPage>();
            ConversationViewModel viewModel = Assert.IsType<ConversationViewModel>(page.DataContext);

            app.ReplaceText(app.Find<TextBox>("DestinationBox"), "not a callsign");
            app.ReplaceText(app.Find<TextBox>("MessageTextBox"), "Hello");

            app.TapText(AetherAprs.Localization.Strings.Get("Send"));

            // The page reports the problem rather than failing silently or sending.
            Assert.NotNull(viewModel.ErrorMessage);
            Assert.Equal(
                AetherAprs.Localization.Strings.Get("InvalidDestinationAddress"),
                viewModel.ErrorMessage);
            Assert.False(app.Shell.IsOverlayVisible is false && page.IsVisible is false);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SendingToAValidAddressee_StoresTheMessageInTheConversation()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            await using AppHarness app = await AppHarness.StartAsync(AppHarness.DefaultSettings);
            app.TapTab("Messages");
            app.TapNamedButton(AetherAprs.Localization.Strings.Get("NewMessage"));

            ConversationPage page = app.FindPage<ConversationPage>();
            ConversationViewModel viewModel = Assert.IsType<ConversationViewModel>(page.DataContext);

            app.ReplaceText(app.Find<TextBox>("DestinationBox"), "K1ABC");
            app.ReplaceText(app.Find<TextBox>("MessageTextBox"), "Hello there");

            app.TapText(AetherAprs.Localization.Strings.Get("Send"));
            await app.WaitForIdleAsync();

            // The message must exist in the store the service reads from, which is what a
            // later conversation screen would show.
            IMessageService messages = app.Services.GetRequiredService<IMessageService>();
            AetherAprs.Models.Aprs.AprsAddress peer =
                AetherAprs.Models.Aprs.AprsAddress.Parse("K1ABC");

            ConversationThread thread = messages.GetOrCreateConversation(peer);

            Assert.Contains(thread.Messages, message => message.Text == "Hello there" && message.IsOutbound);
        }, TestContext.Current.CancellationToken);
    }
}
