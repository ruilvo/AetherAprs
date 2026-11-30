// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration.Settings;
using AetherAprs.Factories.ViewModels;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Messaging;
using AetherAprs.Services.Messaging;
using AetherAprs.Tests.Helpers;
using AetherAprs.ViewModels;
using AetherAprs.ViewModels.Components;
using AetherAprs.ViewModels.Pages;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.ViewModels.Pages;

public sealed class ConversationViewModelTests : TestFixtureBase
{
    [Fact]
    public void Initialize_ReflectsExistingMessages()
    {
        AprsAddress peer = AprsAddress.FromCallsign(new Callsign("K0PEER", 1));
        FakeMessageService messageService = new();
        ConversationThread thread = messageService.GetOrCreateConversation(peer);
        thread.Add(new StoredMessage
        {
            Peer = peer,
            Text = "Hello",
            Timestamp = DateTimeOffset.UtcNow,
            IsOutbound = false
        });

        ConversationViewModel vm = CreateViewModel(messageService);
        vm.Initialize(peer);

        Assert.Equal("K0PEER-1", vm.Title);
        Assert.False(vm.IsDestinationEditable);
        StoredMessage item = Assert.Single(vm.Messages);
        Assert.Equal("Hello", item.Text);
    }

    [Fact]
    public void Initialize_SubscribesToInboundMessagesWhileOpen()
    {
        AprsAddress peer = AprsAddress.FromCallsign(new Callsign("K0PEER", 1));
        FakeMessageService messageService = new();
        ConversationViewModel vm = CreateViewModel(messageService);
        vm.Initialize(peer);

        messageService.GetOrCreateConversation(peer).Add(new StoredMessage
        {
            Peer = peer,
            Text = "Inbound",
            Timestamp = DateTimeOffset.UtcNow,
            IsOutbound = false
        });

        StoredMessage item = Assert.Single(vm.Messages);
        Assert.Equal("Inbound", item.Text);
    }

    [Fact]
    public async Task SendAsync_RejectsInvalidDestination()
    {
        ConversationViewModel vm = CreateViewModel(new FakeMessageService());
        vm.InitializeNew();
        vm.DestinationAddress = "@@@";
        vm.MessageText = "Hi";

        await vm.SendCommand.ExecuteAsync(null);

        Assert.NotNull(vm.ErrorMessage);
        Assert.Contains("valid destination", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendCommand_WhenTheMessageServiceCompletesOnAPoolThread_StaysOnTheCallingThread()
    {
        // The send writes the bound state of the page (title, destination, composer) and
        // then tells the button its command can run again. Avalonia's Button reads the
        // command whenever that notification arrives and refuses to do so from any other
        // thread, so a continuation on the pool aborted the app after the message had
        // already been queued for transmission.
        using UiThreadPump pump = UiThreadPump.Install();
        int callingThreadId = pump.ThreadId;

        IMessageService messageService = Substitute.For<IMessageService>();
        ConversationThread thread = new(new AprsAddress("CT2IWW", 5));
        messageService.GetOrCreateConversation(Arg.Any<AprsAddress>()).Returns(thread);
        messageService
            .SendAsync(Arg.Any<AprsAddress>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.Run(() => { }));

        ConversationViewModel viewModel = CreateViewModel(messageService);
        viewModel.InitializeNew();
        viewModel.DestinationAddress = "CT2IWW-5";
        viewModel.MessageText = "Teste";

        List<int> notifiedThreads = [];
        viewModel.SendCommand.CanExecuteChanged += (_, _) =>
            notifiedThreads.Add(Environment.CurrentManagedThreadId);
        viewModel.PropertyChanged += (_, _) =>
            notifiedThreads.Add(Environment.CurrentManagedThreadId);

        Task sendTask = viewModel.SendCommand.ExecuteAsync(null);
        pump.Drain(sendTask);
        await sendTask;

        Assert.NotEmpty(notifiedThreads);
        Assert.All(notifiedThreads, threadId => Assert.Equal(callingThreadId, threadId));
        Assert.False(viewModel.IsSending);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(string.Empty, viewModel.MessageText);
    }

    [Fact]
    public void CreateTemplateDialog_ExistingConversation_PassesPeerTemplatesAndDestination()
    {
        AprsAddress peer = new("SOTA", 1);
        IMessageTemplateService templateService = Substitute.For<IMessageTemplateService>();
        List<MessageTemplate> expectedTemplates = [new() { Name = "SOTA spot" }];
        templateService.GetTemplatesForPeer(peer).Returns(expectedTemplates);

        MessageTemplateDialogViewModel dialog = new();
        IMessageTemplateDialogViewModelFactory templateDialogFactory = Substitute.For<IMessageTemplateDialogViewModelFactory>();
        templateDialogFactory
            .Create(Arg.Any<IReadOnlyList<MessageTemplate>>(), Arg.Any<string?>())
            .Returns(dialog);

        ConversationViewModel vm = CreateViewModel(new FakeMessageService(), templateService, templateDialogFactory);
        vm.Initialize(peer);

        MessageTemplateDialogViewModel result = vm.CreateTemplateDialog();

        Assert.Same(dialog, result);
        templateDialogFactory.Received().Create(expectedTemplates, "SOTA-1");
    }

    [Fact]
    public void CreateTemplateDialog_NewConversationWithoutDestination_PassesAllTemplatesAndNullDestination()
    {
        IMessageTemplateService templateService = Substitute.For<IMessageTemplateService>();
        List<MessageTemplate> allTemplates = [new() { Name = "Generic" }];
        templateService.Templates.Returns(allTemplates);

        MessageTemplateDialogViewModel dialog = new();
        IMessageTemplateDialogViewModelFactory templateDialogFactory = Substitute.For<IMessageTemplateDialogViewModelFactory>();
        templateDialogFactory
            .Create(Arg.Any<IReadOnlyList<MessageTemplate>>(), Arg.Any<string?>())
            .Returns(dialog);

        ConversationViewModel vm = CreateViewModel(new FakeMessageService(), templateService, templateDialogFactory);
        vm.InitializeNew();

        MessageTemplateDialogViewModel result = vm.CreateTemplateDialog();

        Assert.Same(dialog, result);
        templateDialogFactory.Received().Create(allTemplates, null);
    }

    [Fact]
    public void CreateTemplateDialog_NewConversationWithTypedDestination_PassesPeerTemplatesAndNullDestination()
    {
        AprsAddress peer = new("K0PEER");
        IMessageTemplateService templateService = Substitute.For<IMessageTemplateService>();
        List<MessageTemplate> expectedTemplates = [new() { Name = "Peer spot" }];
        templateService.GetTemplatesForPeer(peer).Returns(expectedTemplates);

        MessageTemplateDialogViewModel dialog = new();
        IMessageTemplateDialogViewModelFactory templateDialogFactory = Substitute.For<IMessageTemplateDialogViewModelFactory>();
        templateDialogFactory
            .Create(Arg.Any<IReadOnlyList<MessageTemplate>>(), Arg.Any<string?>())
            .Returns(dialog);

        ConversationViewModel vm = CreateViewModel(new FakeMessageService(), templateService, templateDialogFactory);
        vm.InitializeNew();
        vm.DestinationAddress = "K0PEER";

        MessageTemplateDialogViewModel result = vm.CreateTemplateDialog();

        Assert.Same(dialog, result);
        templateDialogFactory.Received().Create(expectedTemplates, null);
    }

    [Fact]
    public void CreateTemplateDialog_NewConversationWithTypedTacticalAddress_ScopesTemplatesToIt()
    {
        AprsAddress peer = new("APRS2SOTA");
        IMessageTemplateService templateService = Substitute.For<IMessageTemplateService>();
        List<MessageTemplate> expectedTemplates = [new() { Name = "SOTA spot" }];
        templateService.GetTemplatesForPeer(peer).Returns(expectedTemplates);

        MessageTemplateDialogViewModel dialog = new();
        IMessageTemplateDialogViewModelFactory templateDialogFactory = Substitute.For<IMessageTemplateDialogViewModelFactory>();
        templateDialogFactory
            .Create(Arg.Any<IReadOnlyList<MessageTemplate>>(), Arg.Any<string?>())
            .Returns(dialog);

        ConversationViewModel vm = CreateViewModel(new FakeMessageService(), templateService, templateDialogFactory);
        vm.InitializeNew();
        vm.DestinationAddress = "APRS2SOTA";

        MessageTemplateDialogViewModel result = vm.CreateTemplateDialog();

        Assert.Same(dialog, result);
        templateService.Received(1).GetTemplatesForPeer(peer);
        templateDialogFactory.Received().Create(expectedTemplates, null);
    }

    [Fact]
    public void ApplyTemplateResult_EditableDestination_SetsMessageTextAndDestination()
    {
        ConversationViewModel vm = CreateViewModel(new FakeMessageService());
        vm.InitializeNew();

        vm.ApplyTemplateResult(new MessageTemplateDialogResult("Summit report", "W7SUM"));

        Assert.Equal("Summit report", vm.MessageText);
        Assert.Equal("W7SUM", vm.DestinationAddress);
    }

    [Fact]
    public void ApplyTemplateResult_LockedDestination_SetsOnlyMessageText()
    {
        AprsAddress peer = AprsAddress.FromCallsign(new Callsign("K0PEER", 1));
        ConversationViewModel vm = CreateViewModel(new FakeMessageService());
        vm.Initialize(peer);

        vm.ApplyTemplateResult(new MessageTemplateDialogResult("Summit report", "W7SUM"));

        Assert.Equal("Summit report", vm.MessageText);
        Assert.Equal("K0PEER-1", vm.DestinationAddress);
    }

    [Fact]
    public async Task CancelSend_Command_CancelsTheMessageItWasGiven()
    {
        AprsAddress peer = AprsAddress.FromCallsign(new Callsign("K0PEER", 1));
        IMessageService messageService = Substitute.For<IMessageService>();
        messageService.GetOrCreateConversation(peer).Returns(new ConversationThread(peer));
        messageService.CancelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        ConversationViewModel vm = CreateViewModel(messageService);
        vm.Initialize(peer);
        Guid logicalId = Guid.CreateVersion7();
        StoredMessage message = new()
        {
            Peer = peer,
            Text = "Ping",
            Timestamp = DateTimeOffset.UtcNow,
            IsOutbound = true,
            LogicalId = logicalId,
            DeliveryStatus = MessageDeliveryStatus.Pending
        };

        await vm.CancelSendCommand.ExecuteAsync(message);

        await messageService.Received(1).CancelAsync(logicalId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancelSend_ForAMessageWithoutADurableRecord_DoesNotTouchTheService()
    {
        AprsAddress peer = AprsAddress.FromCallsign(new Callsign("K0PEER", 1));
        IMessageService messageService = Substitute.For<IMessageService>();
        messageService.GetOrCreateConversation(peer).Returns(new ConversationThread(peer));
        ConversationViewModel vm = CreateViewModel(messageService);
        vm.Initialize(peer);
        StoredMessage message = new()
        {
            Peer = peer,
            Text = "Ping",
            Timestamp = DateTimeOffset.UtcNow,
            IsOutbound = true,
            DeliveryStatus = MessageDeliveryStatus.Pending
        };

        await vm.CancelSendCommand.ExecuteAsync(message);

        await messageService.DidNotReceive().CancelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    private static ConversationViewModel CreateViewModel(
        IMessageService messageService,
        IMessageTemplateService? templateService = null,
        IMessageTemplateDialogViewModelFactory? templateDialogFactory = null,
        IActiveConversationTracker? activeConversationTracker = null) => new(
            messageService,
            templateService ?? Substitute.For<IMessageTemplateService>(),
            templateDialogFactory ?? Substitute.For<IMessageTemplateDialogViewModelFactory>(),
            NullLogger<ConversationViewModel>.Instance,
            activeConversationTracker);

    private sealed class FakeMessageService : IMessageService
    {
        private readonly List<ConversationThread> _conversations = [];

        public IReadOnlyList<ConversationThread> Conversations => _conversations;

        public event EventHandler? ConversationsChanged;

        public ConversationThread GetOrCreateConversation(AprsAddress peer)
        {
            foreach (ConversationThread existing in _conversations)
            {
                if (existing.Peer.Equals(peer))
                {
                    return existing;
                }
            }

            ConversationThread thread = new(peer);
            _conversations.Add(thread);
            ConversationsChanged?.Invoke(this, EventArgs.Empty);
            return thread;
        }

        public Task SendAsync(AprsAddress addressee, string text, CancellationToken cancellationToken = default)
        {
            ConversationThread thread = GetOrCreateConversation(addressee);
            thread.Add(new StoredMessage
            {
                Peer = addressee,
                Text = text,
                Timestamp = DateTimeOffset.UtcNow,
                IsOutbound = true
            });
            ConversationsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<bool> CancelAsync(Guid logicalId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    [Fact]
    public void InitializeAndDetach_TrackTheVisibleConversation()
    {
        FakeMessageService messageService = new();
        ActiveConversationTracker tracker = new();
        ConversationViewModel vm = CreateViewModel(messageService, activeConversationTracker: tracker);
        AprsAddress peer = AprsAddress.FromCallsign(new Callsign("K0PEER", 1));

        vm.Initialize(peer);
        Assert.Equal(peer, tracker.Peer);

        vm.Detach();
        Assert.Null(tracker.Peer);
    }

    [Fact]
    public void InitializeNew_ClearsTheVisibleConversation()
    {
        FakeMessageService messageService = new();
        ActiveConversationTracker tracker = new();
        ConversationViewModel vm = CreateViewModel(messageService, activeConversationTracker: tracker);

        vm.Initialize(AprsAddress.FromCallsign(new Callsign("K0PEER", 1)));
        vm.InitializeNew();

        Assert.Null(tracker.Peer);
    }
}
