// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using AetherAprs.Data;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Messaging;
using AetherAprs.Models.Aprs;
using AetherAprs.Models.Messaging;
using AetherAprs.Services.Messaging;
using AetherAprs.Tests.Helpers;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AetherAprs.Tests.Data;

public sealed class OutboxMessageStoreTests : IAsyncDisposable
{
    private static readonly AprsAddress Peer = AprsAddress.FromCallsign(new Callsign("K0OTH", 7));

    private readonly TempAppDatabase _database;
    private readonly SqliteRuntimeWriter _writer;
    private readonly TestClock _clock = new();
    private readonly OutboxMessageStore _store;

    public OutboxMessageStoreTests()
    {
        _database = TempAppDatabase.CreateEmpty();
        using (AppDbContext context = _database.CreateContext())
        {
            context.Database.EnsureCreated();
        }

        _writer = new SqliteRuntimeWriter(_database.Factory);
        _store = new OutboxMessageStore(
            _writer,
            new SqliteRuntimeReader(_database.Factory),
            _clock,
            NullLogger<OutboxMessageStore>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync().ConfigureAwait(false);
        _database.Dispose();
    }

    [Fact]
    public async Task EnqueueAsync_FiveConcurrentSendsForOneLogicalMessage_CreateOneDurableRecord()
    {
        Guid messageId = Guid.CreateVersion7();
        OutboxMessageDraft draft = CreateDraft(messageId);

        OutboxEnqueueResult[] results = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(_ => _store.EnqueueAsync(draft, TestContext.Current.CancellationToken)));

        Assert.Single(results, result => result.IsNew);
        Assert.All(results, result => Assert.Equal(messageId, result.Id));
        Assert.All(results, result => Assert.Equal(1, result.MessageNumber));
        Assert.All(results, result => Assert.Equal(MessageDeliveryStatus.Pending, result.Status));

        await using AppDbContext context = _database.CreateContext();
        Assert.Equal(1, await context.OutboxMessages.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RecordAttemptAsync_IncrementsAttemptCountOnTheRecord()
    {
        OutboxMessageDraft draft = CreateDraft(Guid.CreateVersion7());
        await _store.EnqueueAsync(draft, TestContext.Current.CancellationToken);

        await _store.RecordAttemptAsync(draft.Id, draft.NextAttemptAt!.Value, TestContext.Current.CancellationToken);
        OutboxTransitionResult second = await _store.RecordAttemptAsync(
            draft.Id, draft.NextAttemptAt!.Value, TestContext.Current.CancellationToken);

        Assert.Equal(OutboxTransitionOutcome.Applied, second.Outcome);
        Assert.NotNull(second.Message);
        Assert.Equal(2, second.Message.AttemptCount);

        await using AppDbContext context = _database.CreateContext();
        Assert.Equal(2, Assert.Single(context.OutboxMessages).AttemptCount);
    }

    [Fact]
    public async Task ApplyDeliveryOutcomeAsync_DuplicateOrLateOutcome_NeverRegressesTerminalState()
    {
        OutboxMessageDraft draft = CreateDraft(Guid.CreateVersion7());
        OutboxEnqueueResult enqueued = await _store.EnqueueAsync(draft, TestContext.Current.CancellationToken);

        OutboxTransitionResult acknowledged = await _store.ApplyDeliveryOutcomeAsync(
            enqueued.Id, MessageDeliveryStatus.Acknowledged,
            TestContext.Current.CancellationToken);
        OutboxTransitionResult lateRejection = await _store.ApplyDeliveryOutcomeAsync(
            enqueued.Id, MessageDeliveryStatus.Rejected,
            TestContext.Current.CancellationToken);

        Assert.Equal(OutboxTransitionOutcome.Applied, acknowledged.Outcome);
        Assert.Equal(OutboxTransitionOutcome.AlreadyTerminal, lateRejection.Outcome);
        Assert.Equal(MessageDeliveryStatus.Acknowledged, lateRejection.Message!.Status);
    }

    [Fact]
    public async Task ApplyDeliveryOutcomeAsync_ForAnUnknownIdentity_IsIgnored()
    {
        await _store.EnqueueAsync(CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);

        OutboxTransitionResult result = await _store.ApplyDeliveryOutcomeAsync(
            Guid.CreateVersion7(),
            MessageDeliveryStatus.Acknowledged,
            TestContext.Current.CancellationToken);

        Assert.Equal(OutboxTransitionOutcome.UnknownMessage, result.Outcome);
        Assert.Single(await _store.GetOpenAsync(
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NumberReservation_BlocksReuseUntilTheGuardExpires_ThenTheNumberIsFreeAgain()
    {
        OutboxEnqueueResult first = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        await _store.ApplyDeliveryOutcomeAsync(
            first.Id, MessageDeliveryStatus.Acknowledged,
            TestContext.Current.CancellationToken);

        OutboxEnqueueResult guarded = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        Assert.Equal(2, guarded.MessageNumber);

        _clock.Advance(OutboxMessageStore.NumberReuseGuard + TimeSpan.FromSeconds(1));

        OutboxEnqueueResult reused = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        Assert.Equal(1, reused.MessageNumber);

        await using AppDbContext context = _database.CreateContext();
        Assert.Equal(
            MessageDeliveryStatus.Acknowledged,
            (await context.OutboxMessages
                .Where(message => message.Id == first.Id)
                .ToListAsync(TestContext.Current.CancellationToken))
            .Single()
            .Status);
        Assert.Equal(3, await context.OutboxMessages.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EnqueueAsync_WhenEveryNumberIsReserved_QueuesInsteadOfReusingOne()
    {
        OutboxMessageStore limited = new(
            _writer,
            new SqliteRuntimeReader(_database.Factory),
            _clock,
            NullLogger<OutboxMessageStore>.Instance,
            maximumWireNumber: 1);

        OutboxEnqueueResult first = await limited.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        OutboxEnqueueResult blocked = await limited.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);

        Assert.Equal(1, first.MessageNumber);
        Assert.Null(blocked.MessageNumber);
        Assert.Equal(MessageDeliveryStatus.Queued, blocked.Status);

        await limited.ApplyDeliveryOutcomeAsync(
            first.Id, MessageDeliveryStatus.Acknowledged,
            TestContext.Current.CancellationToken);
        _clock.Advance(OutboxMessageStore.NumberReuseGuard + TimeSpan.FromSeconds(1));

        OutboxTransitionResult promoted = await limited.TryReserveNumberAsync(
            blocked.Id, _clock.GetUtcNow(), _clock.GetUtcNow(), TestContext.Current.CancellationToken);

        Assert.Equal(OutboxTransitionOutcome.Applied, promoted.Outcome);
        Assert.Equal(1, promoted.Message!.MessageNumber);
        Assert.Equal(MessageDeliveryStatus.Pending, promoted.Message.Status);
    }

    [Fact]
    public async Task ExpireAsync_MarksOpenWorkExpired_AndRestorableQueriesSkipIt()
    {
        OutboxMessageDraft expiring = CreateDraft(Guid.CreateVersion7(), expiresAt: _clock.GetUtcNow().AddSeconds(-1));
        await _store.EnqueueAsync(expiring, TestContext.Current.CancellationToken);

        IReadOnlyList<OutboxMessageSnapshot> expired = await _store.ExpireAsync(
            _clock.GetUtcNow(), TestContext.Current.CancellationToken);
        IReadOnlyList<OutboxMessageSnapshot> open = await _store.GetOpenAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(MessageDeliveryStatus.Expired, Assert.Single(expired).Status);
        Assert.Empty(open);
    }

    [Fact]
    public async Task SweepAsync_RemovesTerminalRowsOlderThanTheCutoff_ButKeepsOpenWork()
    {
        OutboxEnqueueResult pending = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        OutboxEnqueueResult terminal = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        await _store.ApplyDeliveryOutcomeAsync(
            terminal.Id, MessageDeliveryStatus.Rejected,
            TestContext.Current.CancellationToken);
        await _store.RecordAttemptAsync(
            pending.Id, _clock.GetUtcNow().AddMinutes(1), TestContext.Current.CancellationToken);

        DateTimeOffset now = _clock.GetUtcNow();
        OutboxRetentionResult immediately = await _store.SweepAsync(
            now, now, TestContext.Current.CancellationToken);

        _clock.Advance(TimeSpan.FromMinutes(1));
        DateTimeOffset later = _clock.GetUtcNow();
        OutboxRetentionResult afterCutoff = await _store.SweepAsync(
            later, later.AddSeconds(-30), TestContext.Current.CancellationToken);

        await using AppDbContext context = _database.CreateContext();
        OutboxMessageRecord remaining = Assert.Single(context.OutboxMessages);
        Assert.Equal(pending.Id, remaining.Id);
        Assert.Equal(0, immediately.ExpiredMessages);
        Assert.Equal(0, immediately.RemovedMessages);
        Assert.Equal(0, afterCutoff.ExpiredMessages);
        Assert.Equal(1, afterCutoff.RemovedMessages);
    }

    [Fact]
    public async Task MessageCommitted_FailingSubscriber_DoesNotFailTheCommandOrOtherSubscribers()
    {
        List<Guid> delivered = [];
        _store.MessageCommitted += (_, _) => throw new InvalidOperationException("subscriber failure");
        _store.MessageCommitted += (_, args) => delivered.Add(args.Message.Id);

        OutboxEnqueueResult enqueued = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);

        Assert.Contains(enqueued.Id, delivered);
    }

    [Fact]
    public async Task CancelAsync_MarksAnOpenMessageCanceledAndDropsItFromOpenWork()
    {
        OutboxEnqueueResult enqueued = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);

        OutboxTransitionResult cancelled = await _store.CancelAsync(
            enqueued.Id, TestContext.Current.CancellationToken);

        Assert.Equal(OutboxTransitionOutcome.Applied, cancelled.Outcome);
        Assert.Equal(MessageDeliveryStatus.Canceled, cancelled.Message?.Status);
        Assert.Empty(await _store.GetOpenAsync(500, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CancelAsync_OnAMessageThatAlreadyResolved_ReportsAlreadyTerminal()
    {
        OutboxEnqueueResult enqueued = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        await _store.ApplyDeliveryOutcomeAsync(
            enqueued.Id, MessageDeliveryStatus.Acknowledged, TestContext.Current.CancellationToken);

        OutboxTransitionResult cancelled = await _store.CancelAsync(
            enqueued.Id, TestContext.Current.CancellationToken);

        Assert.Equal(OutboxTransitionOutcome.AlreadyTerminal, cancelled.Outcome);
        Assert.Equal(MessageDeliveryStatus.Acknowledged, cancelled.Message?.Status);
    }

    [Fact]
    public async Task RecordRouteAsync_KeepsEveryPortTheMessageWentOutOn()
    {
        OutboxEnqueueResult enqueued = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        Guid firstPort = Guid.CreateVersion7();
        Guid secondPort = Guid.CreateVersion7();

        await _store.RecordRouteAsync(
            enqueued.Id, [firstPort, secondPort], TestContext.Current.CancellationToken);

        OutboxMessageSnapshot? stored = await _store.GetAsync(
            enqueued.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(stored);
        Assert.Equal([firstPort, secondPort], stored.RoutePortIds);
    }

    [Fact]
    public async Task RecordRouteAsync_OnAMessageThatAlreadyResolved_LeavesTheRouteAlone()
    {
        OutboxEnqueueResult enqueued = await _store.EnqueueAsync(
            CreateDraft(Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        Guid port = Guid.CreateVersion7();
        await _store.RecordRouteAsync(enqueued.Id, [port], TestContext.Current.CancellationToken);
        await _store.ApplyDeliveryOutcomeAsync(
            enqueued.Id, MessageDeliveryStatus.Acknowledged, TestContext.Current.CancellationToken);

        OutboxTransitionResult late = await _store.RecordRouteAsync(
            enqueued.Id, [Guid.CreateVersion7()], TestContext.Current.CancellationToken);

        Assert.Equal(OutboxTransitionOutcome.AlreadyTerminal, late.Outcome);
        Assert.Equal([port], late.Message?.RoutePortIds);
    }

    private OutboxMessageDraft CreateDraft(Guid id, DateTimeOffset? expiresAt = null) => new(
        id,
        Peer,
        "Hello",
        _clock.GetUtcNow(),
        expiresAt ?? _clock.GetUtcNow().AddMinutes(15),
        PortId: null,
        _clock.GetUtcNow().AddSeconds(30));
}
