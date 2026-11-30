// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

using AetherAprs.Configuration.Settings;
using AetherAprs.Factories.ViewModels;
using AetherAprs.Helpers;
using AetherAprs.Localization;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Messaging;
using AetherAprs.Services.Messaging;
using AetherAprs.ViewModels.Components;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

namespace AetherAprs.ViewModels.Pages;

public partial class ConversationViewModel(
    IMessageService messageService,
    IMessageTemplateService templateService,
    IMessageTemplateDialogViewModelFactory templateDialogFactory,
    ILogger<ConversationViewModel>? logger = null,
    IActiveConversationTracker? activeConversationTracker = null) : ViewModelBase, IOverlayRetireable
{
    private ConversationThread? _thread;
    private bool _isNewConversation;

    [ObservableProperty]
    public partial string Title { get; set; } = Strings.Get("NewMessage");

    [ObservableProperty]
    public partial string DestinationAddress { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MessageText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool IsDestinationEditable { get; set; } = true;

    [ObservableProperty]
    public partial bool IsSending { get; set; }

    public ObservableCollection<StoredMessage> Messages { get; } = [];

    public void InitializeNew()
    {
        DetachThread();
        _isNewConversation = true;
        _thread = null;
        activeConversationTracker?.Activate(null);
        Title = Strings.Get("NewMessage");
        DestinationAddress = string.Empty;
        MessageText = string.Empty;
        ErrorMessage = null;
        IsDestinationEditable = true;
        Messages.Clear();
    }

    public void Initialize(AprsAddress peer)
    {
        _isNewConversation = false;
        Title = peer.ToString();
        DestinationAddress = peer.ToString();
        MessageText = string.Empty;
        ErrorMessage = null;
        IsDestinationEditable = false;
        activeConversationTracker?.Activate(peer);
        AttachThread(messageService.GetOrCreateConversation(peer));
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        ErrorMessage = null;

        if (!AprsAddress.TryParse(DestinationAddress, out AprsAddress addressee))
        {
            ErrorMessage = Strings.Get("InvalidDestinationAddress");
            return;
        }

        if (string.IsNullOrWhiteSpace(MessageText))
        {
            ErrorMessage = Strings.Get("MessageTextRequired");
            return;
        }

        IsSending = true;
        try
        {
            await messageService.SendAsync(addressee, MessageText).ConfigureAwait(true);
            logger?.LogInformation("Message sent to {Addressee}", addressee);
            ConversationThread thread = messageService.GetOrCreateConversation(addressee);
            if (_isNewConversation)
            {
                _isNewConversation = false;
                IsDestinationEditable = false;
                Title = addressee.ToString();
                DestinationAddress = addressee.ToString();
                AttachThread(thread);
            }
            else if (!ReferenceEquals(_thread, thread))
            {
                AttachThread(thread);
            }
            else
            {
                SyncMessages();
            }

            MessageText = string.Empty;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to send message to {Addressee}", DestinationAddress);
            ErrorMessage = UserFacingFailure.Describe(ex);
        }
        finally
        {
            IsSending = false;
            SendCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanSend() => !IsSending;

    /// <summary>
    /// Stops an outbound message that is still waiting. The durable record is
    /// cancelled, so it is not retried and a late acknowledgment cannot revive it.
    /// </summary>
    /// <param name="message">The conversation entry the operator tapped on.</param>
    [RelayCommand]
    private async Task CancelSendAsync(StoredMessage? message)
    {
        if (message?.LogicalId is not { } logicalId)
        {
            return;
        }

        try
        {
            await messageService.CancelAsync(logicalId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to cancel the outbound message");
            ErrorMessage = UserFacingFailure.Describe(ex);
        }
    }

    /// <summary>
    /// Creates a template picker dialog for the current conversation state.
    /// When the destination parses to an address the templates are scoped to
    /// that peer; otherwise all templates are offered. For existing
    /// conversations the dialog is locked to the peer address; for new ones
    /// the selected template may prefill the destination.
    /// </summary>
    public MessageTemplateDialogViewModel CreateTemplateDialog()
    {
        IReadOnlyList<MessageTemplate> templates;
        if (AprsAddress.TryParse(DestinationAddress, out AprsAddress parsedPeer))
        {
            templates = templateService.GetTemplatesForPeer(parsedPeer);
        }
        else
        {
            templates = templateService.Templates;
        }

        return templateDialogFactory.Create(templates, IsDestinationEditable ? null : DestinationAddress);
    }

    /// <summary>
    /// Applies a template dialog result to the compose fields. The destination
    /// is only taken from the result while the destination is still editable;
    /// existing conversations stay locked to their peer.
    /// </summary>
    public void ApplyTemplateResult(MessageTemplateDialogResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        MessageText = result.Text;
        if (IsDestinationEditable)
        {
            DestinationAddress = result.Destination;
        }
    }

    /// <summary>
    /// Detaches from the conversation thread's change notifications. Must be called
    /// when the view model is retired, otherwise it stays rooted via the singleton
    /// <see cref="IMessageService.Conversations"/> collection (memory leak fix).
    /// </summary>
    public void Detach()
    {
        AprsAddress? peer = _thread?.Peer;
        DetachThread();
        _thread = null;
        if (peer.HasValue)
        {
            activeConversationTracker?.Clear(peer.Value);
        }
    }

    /// <inheritdoc />
    public void OnRetiredFromOverlay() => Detach();

    private void AttachThread(ConversationThread thread)
    {
        DetachThread();
        _thread = thread;
        _thread.MessagesChanged += OnThreadMessagesChanged;
        SyncMessages();
    }

    private void DetachThread() =>
        _thread?.MessagesChanged -= OnThreadMessagesChanged;

    private void OnThreadMessagesChanged(object? sender, EventArgs e) =>
        SyncMessages();

    private void SyncMessages()
    {
        Messages.Clear();
        if (_thread == null)
        {
            return;
        }

        foreach (StoredMessage message in _thread.Messages)
        {
            Messages.Add(message);
        }
    }
}
