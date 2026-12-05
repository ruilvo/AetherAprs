// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Factories.ViewModels;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Messaging;
using AetherAprs.Services.Messaging;
using AetherAprs.ViewModels.Pages;
using AetherAprs.Views.Pages;

using Avalonia.Controls;
using Avalonia.VisualTree;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.Headless;

/// <summary>
/// Renders the real conversation page so the cancel affordance on a pending
/// message is exercised end to end: the button has to exist, be visible only while
/// the message can still be stopped, and be wired to the command that stops it.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class ConversationPageCancelButtonTests
{
    private static readonly AprsAddress Peer = AprsAddress.FromCallsign(new Callsign("K0PEER", 1));

    [Fact]
    public async Task PendingMessage_ShowsTheCancelButton_ThatCancelsTheSend()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            Guid logicalId = Guid.CreateVersion7();
            (ConversationViewModel viewModel, IMessageService messageService) =
                CreateViewModel(CreateMessage(logicalId, MessageDeliveryStatus.Pending));
            Window window = ShowPage(viewModel);

            try
            {
                Button cancel = FindCancelButtons(window).Single();
                Assert.True(cancel.IsVisible, "a pending message must offer a way to stop it");

                cancel.Command!.Execute(cancel.CommandParameter);
                HeadlessUi.Settle();

                await messageService.Received(1).CancelAsync(logicalId, Arg.Any<CancellationToken>());
            }
            finally
            {
                // A window left open keeps its controls in the shared visual registry,
                // so the next test in this collection would see them too.
                window.Close();
                HeadlessUi.Settle();
            }
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AcknowledgedMessage_HidesTheCancelButton()
    {
        await HeadlessUi.RunAsync(() =>
        {
            (ConversationViewModel viewModel, IMessageService _) =
                CreateViewModel(CreateMessage(Guid.CreateVersion7(), MessageDeliveryStatus.Acknowledged));
            Window window = ShowPage(viewModel);

            try
            {
                Assert.All(
                    FindCancelButtons(window),
                    button => Assert.False(button.IsVisible, "an acknowledged message cannot be cancelled"));
            }
            finally
            {
                window.Close();
                HeadlessUi.Settle();
            }
        }, TestContext.Current.CancellationToken);
    }

    private static StoredMessage CreateMessage(Guid logicalId, MessageDeliveryStatus status) => new()
    {
        Peer = Peer,
        Text = "Ping",
        Timestamp = DateTimeOffset.UtcNow,
        IsOutbound = true,
        LogicalId = logicalId,
        MessageNumber = 1,
        MaxRetries = 3,
        DeliveryStatus = status
    };

    private static (ConversationViewModel ViewModel, IMessageService MessageService) CreateViewModel(
        StoredMessage message)
    {
        ConversationThread thread = new(Peer);
        thread.Add(message);
        IMessageService messageService = Substitute.For<IMessageService>();
        messageService.GetOrCreateConversation(Peer).Returns(thread);
        messageService.CancelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);

        ConversationViewModel viewModel = new(
            messageService,
            Substitute.For<IMessageTemplateService>(),
            Substitute.For<IMessageTemplateDialogViewModelFactory>(),
            NullLogger<ConversationViewModel>.Instance);
        viewModel.Initialize(Peer);
        return (viewModel, messageService);
    }

    private static Window ShowPage(ConversationViewModel viewModel)
    {
        Window window = new() { Width = 360, Height = 640, Content = new ConversationPage { DataContext = viewModel } };
        window.Show();
        HeadlessUi.Settle();
        window.UpdateLayout();
        HeadlessUi.Settle();
        window.UpdateLayout();
        return window;
    }

    private static List<Button> FindCancelButtons(Window window)
    {
        ConversationPage page = window.GetVisualDescendants().OfType<ConversationPage>().Single();
        ConversationViewModel viewModel = (ConversationViewModel)page.DataContext!;
        return [.. page.GetVisualDescendants()
            .OfType<Button>()
            .Where(button => ReferenceEquals(button.Command, viewModel.CancelSendCommand))];
    }
}
