using System.Net;
using Ledger.Api.Features.Outbox;
using Ledger.Api.Features.Transactions;
using Ledger.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ledger.IntegrationTests.Outbox;

/// <summary>
/// Outbox behaviour against real SQL Server and RabbitMQ. The background loop is off (see LedgerApiFactory),
/// so these tests run <see cref="OutboxDispatcher"/> themselves and control exactly when dispatching happens.
/// </summary>
public class OutboxTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    protected override IReadOnlyDictionary<string, string> Settings { get; } = new Dictionary<string, string>
    {
        ["Outbox:BatchSize"] = "5",
        ["Outbox:LeaseDuration"] = "00:00:02",
    };

    [Fact]
    public async Task Posting_an_entry_writes_exactly_one_outbox_message_and_rejected_or_replayed_requests_write_none()
    {
        var (from, to) = (await Api.CreateFundedAccountAsync(1_000), await Api.CreateAccountAsync());
        var key = Guid.NewGuid().ToString();

        var transfer = await LedgerApi.ReadAsync<TransactionResponse>(await Api.TransferAsync(from.Id, to.Id, 300, idempotencyKey: key));
        await Api.TransferAsync(from.Id, to.Id, 300, idempotencyKey: key); // replay
        (await Api.TransferAsync(from.Id, to.Id, 5_000)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        await using var scope = CreateDbScope();
        var messages = await scope.Db.OutboxMessages.AsNoTracking().ToListAsync(Ct);
        messages.Count.ShouldBe(2); // funding + the transfer
        var message = messages.Where(m => m.Payload.Contains(transfer.Id.ToString(), StringComparison.Ordinal)).ShouldHaveSingleItem();
        message.Type.ShouldBe("TransactionPosted");
        message.ProcessedAt.ShouldBeNull();
        message.Attempts.ShouldBe(0);
    }

    [Fact]
    public async Task Each_entry_is_published_exactly_once_even_when_the_dispatcher_runs_again()
    {
        await using var probe = await BrokerProbe.StartAsync(Infrastructure.RabbitMqConnectionString);
        var transactionIds = await PostTransfersAsync(7); // + 1 funding entry = 8 messages, more than one batch of 5

        await DrainOutboxAsync();
        (await DispatchOnceAsync()).ShouldBe(0); // nothing left: a second run publishes nothing

        await Eventually.TrueAsync(() => probe.For(transactionIds).Count >= transactionIds.Count, "all messages arrived");
        await Task.Delay(500, Ct); // give any duplicate a chance to show up
        var deliveries = probe.For(transactionIds);
        deliveries.Count.ShouldBe(transactionIds.Count);
        deliveries.Select(d => d.Message.TransactionId).ShouldBe(transactionIds, ignoreOrder: true);

        await using var scope = CreateDbScope();
        var outbox = await scope.Db.OutboxMessages.AsNoTracking().ToListAsync(Ct);
        outbox.ShouldAllBe(m => m.ProcessedAt != null && m.Attempts == 1 && m.LockedUntil == null);
        deliveries.Select(d => d.MessageId).ShouldBe(outbox.Select(m => m.Id), ignoreOrder: true); // MessageId = outbox id
    }

    [Fact]
    public async Task Concurrent_dispatchers_never_publish_the_same_message_twice()
    {
        await using var probe = await BrokerProbe.StartAsync(Infrastructure.RabbitMqConnectionString);
        var transactionIds = await PostTransfersAsync(40);

        // Four dispatchers, as if four API instances were running, competing for batches of 5.
        var dispatchers = Enumerable.Range(0, 4).Select(_ => Task.Run(DrainOutboxAsync, Ct));
        await Task.WhenAll(dispatchers);

        await Eventually.TrueAsync(() => probe.For(transactionIds).Count >= transactionIds.Count, "all messages arrived");
        await Task.Delay(500, Ct);
        var deliveries = probe.For(transactionIds);
        deliveries.Count.ShouldBe(transactionIds.Count);
        deliveries.Select(d => d.MessageId).Distinct().Count().ShouldBe(transactionIds.Count);

        await using var scope = CreateDbScope();
        (await scope.Db.OutboxMessages.CountAsync(m => m.ProcessedAt == null, Ct)).ShouldBe(0);
        (await scope.Db.OutboxMessages.SumAsync(m => m.Attempts, Ct)).ShouldBe(transactionIds.Count);
    }

    [Fact]
    public async Task Messages_claimed_by_a_crashed_dispatcher_are_published_after_its_lease_expires()
    {
        await using var probe = await BrokerProbe.StartAsync(Infrastructure.RabbitMqConnectionString);
        var transactionIds = await PostTransfersAsync(1);

        // A dispatcher claimed everything and then died without publishing.
        await using (var scope = CreateDbScope())
        {
            await scope.Db.Database.ExecuteSqlAsync(
                $"UPDATE OutboxMessages SET LockedBy = 'crashed-instance', LockedUntil = DATEADD(second, 2, SYSDATETIMEOFFSET()), Attempts = 1",
                Ct);
        }

        (await DispatchOnceAsync()).ShouldBe(0); // still leased: nobody may touch them
        await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);
        await DrainOutboxAsync();

        await Eventually.TrueAsync(() => probe.For(transactionIds).Count >= transactionIds.Count, "the messages were published");
        await using var verify = CreateDbScope();
        (await verify.Db.OutboxMessages.AsNoTracking().ToListAsync(Ct)).ShouldAllBe(m => m.ProcessedAt != null && m.Attempts == 2);
    }

    [Fact]
    public async Task A_message_published_twice_is_applied_only_once_by_the_consumer()
    {
        await using var probe = await BrokerProbe.StartAsync(Infrastructure.RabbitMqConnectionString);
        await using var consumer = await SampleConsumerHost.StartAsync(Infrastructure);
        var transactionIds = await PostTransfersAsync(3);
        var messageCount = transactionIds.Count;

        await DrainOutboxAsync();
        await Eventually.TrueAsync(
            async () => await consumer.QueryAsync(db => db.ProcessedMessages.CountAsync(Ct)) == messageCount,
            "the consumer processed every message");
        var activityBefore = await consumer.QueryAsync(db => db.AccountActivity.AsNoTracking().ToDictionaryAsync(a => a.AccountId, a => a.PostingCount, Ct));

        // The process "crashed" after the broker confirmed the publishes but before ProcessedAt was written:
        // the dispatcher will publish everything again, with the same MessageIds.
        await using (var scope = CreateDbScope())
        {
            await scope.Db.Database.ExecuteSqlAsync($"UPDATE OutboxMessages SET ProcessedAt = NULL", Ct);
        }

        await DrainOutboxAsync();
        await Eventually.TrueAsync(() => probe.For(transactionIds).Count >= 2 * messageCount, "every message was delivered twice");
        probe.For(transactionIds).GroupBy(d => d.MessageId).ShouldAllBe(g => g.Count() == 2);
        await Task.Delay(1_000, Ct); // let the consumer handle (and skip) the duplicates

        (await consumer.QueryAsync(db => db.ProcessedMessages.CountAsync(Ct))).ShouldBe(messageCount);
        var activityAfter = await consumer.QueryAsync(db => db.AccountActivity.AsNoTracking().ToDictionaryAsync(a => a.AccountId, a => a.PostingCount, Ct));
        activityAfter.ShouldBe(activityBefore);
    }

    [Fact]
    public async Task A_failing_message_records_the_error_and_backs_off_until_attempts_run_out()
    {
        await using (var scope = CreateDbScope())
        {
            scope.Db.OutboxMessages.Add(new OutboxMessage(Guid.CreateVersion7(), "NoSuchMessageType", "{}", DateTimeOffset.UtcNow));
            await scope.Db.SaveChangesAsync(Ct);
        }

        (await DispatchOnceAsync()).ShouldBe(1);

        OutboxMessage failed;
        await using (var scope = CreateDbScope())
        {
            failed = await scope.Db.OutboxMessages.AsNoTracking().SingleAsync(Ct);
        }

        failed.ProcessedAt.ShouldBeNull();
        failed.Attempts.ShouldBe(1);
        failed.LastError.ShouldNotBeNull().ShouldContain("Unknown outbox message type");
        failed.NextAttemptAt.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow);
        failed.LockedUntil.ShouldBeNull();
        (await DispatchOnceAsync()).ShouldBe(0); // backing off

        // Once the attempts are used up the message is parked, however long we wait.
        await using (var scope = CreateDbScope())
        {
            await scope.Db.Database.ExecuteSqlAsync($"UPDATE OutboxMessages SET NextAttemptAt = NULL, Attempts = 10", Ct);
        }

        (await DispatchOnceAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Reconciliation_does_not_leak_snapshot_isolation_into_pooled_connections()
    {
        // Regression: reconciliation reads in a SNAPSHOT transaction. SQL Server keeps a connection's isolation
        // level when the connection goes back to the pool, so the next user of that connection (here the
        // dispatcher, whose claim uses READPAST, which SNAPSHOT forbids) used to fail. Found by running the stack
        // in docker compose.
        var transactionIds = await PostTransfersAsync(3);

        for (var i = 0; i < 5; i++)
        {
            (await Api.ReconcileAsync()).IsConsistent.ShouldBeTrue();
        }

        await DrainOutboxAsync();

        await using var scope = CreateDbScope();
        (await scope.Db.OutboxMessages.CountAsync(m => m.ProcessedAt == null, Ct)).ShouldBe(0);
        (await scope.Db.OutboxMessages.CountAsync(Ct)).ShouldBe(transactionIds.Count);
    }

    private async Task<List<Guid>> PostTransfersAsync(int count)
    {
        var from = await Api.CreateFundedAccountAsync(1_000_000);
        var to = await Api.CreateAccountAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            ids.Add((await Api.TransferOkAsync(from.Id, to.Id, 100 + i)).Id);
        }

        // Include the funding entry, which is also in the outbox.
        await using var scope = CreateDbScope();
        var funding = await scope.Db.JournalEntries.AsNoTracking()
            .Where(e => !ids.Contains(e.Id))
            .Select(e => e.Id)
            .ToListAsync(Ct);
        return [.. ids, .. funding];
    }

    private async Task<int> DispatchOnceAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Ct);
    }

    private async Task DrainOutboxAsync()
    {
        while (await DispatchOnceAsync() > 0)
        {
        }
    }
}

/// <summary>The full path with the real background loop: API → outbox → RabbitMQ → consumer database.</summary>
public class OutboxEndToEndTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    protected override IReadOnlyDictionary<string, string> Settings { get; } = new Dictionary<string, string>
    {
        ["Outbox:DispatcherEnabled"] = "true",
        ["Outbox:PollingInterval"] = "00:00:00.100",
    };

    [Fact]
    public async Task A_transfer_reaches_the_consumer_through_the_background_dispatcher()
    {
        await using var consumer = await SampleConsumerHost.StartAsync(Infrastructure);
        var from = await Api.CreateFundedAccountAsync(10_000);
        var to = await Api.CreateAccountAsync();

        var transfer = await Api.TransferOkAsync(from.Id, to.Id, 2_500);

        await Eventually.TrueAsync(
            () => consumer.QueryAsync(db => db.AccountActivity.AnyAsync(a => a.AccountId == to.Id && a.LastTransactionId == transfer.Id, Ct)),
            "the consumer applied the transfer");
        (await consumer.QueryAsync(db => db.AccountActivity.SingleAsync(a => a.AccountId == from.Id, Ct))).PostingCount.ShouldBe(2); // funding + transfer
    }
}
