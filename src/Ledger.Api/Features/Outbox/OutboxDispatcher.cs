using System.Text.Json;
using Ledger.Api.Observability;
using Ledger.Api.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ledger.Api.Features.Outbox;

/// <summary>
/// Publishes pending outbox messages to the broker. Safe to run in any number of API instances at once.
/// </summary>
/// <remarks>
/// <para>
/// <b>Claiming (lease-based locking).</b> One short, auto-committed UPDATE claims a batch: it picks pending
/// messages whose lease is free (<c>LockedUntil</c> null or in the past), stamps them with this dispatcher's
/// id and a lease expiry, and returns them. <c>UPDLOCK, READPAST</c> make concurrent dispatchers skip rows
/// another claim statement is touching instead of waiting for them, so two instances never claim the same
/// message, and the lease keeps them apart after the statement commits. No database transaction or lock
/// is held while talking to the broker. If a dispatcher crashes mid-batch, its lease expires and another
/// instance picks the messages up.
/// </para>
/// <para>
/// <b>Delivery is at-least-once.</b> If the process dies after the broker confirmed a publish but before
/// <c>ProcessedAt</c> was written, the message is published again after the lease expires. It carries the
/// same MessageId (the outbox id), so consumers deduplicate. Exactly-once delivery would need a transaction
/// spanning the database and the broker, which RabbitMQ does not offer.
/// </para>
/// <para>
/// <b>Failures</b> are recorded (<c>Attempts</c>, <c>LastError</c>) and retried with exponential backoff;
/// after <see cref="OutboxOptions.MaxAttempts"/> a message stays in the table for manual inspection.
/// Messages are published in <c>OccurredAt</c> order within a batch, but there is no global ordering across
/// batches, instances or retries.
/// </para>
/// </remarks>
internal sealed partial class OutboxDispatcher(
    LedgerDbContext db,
    IPublishEndpoint publisher,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    LedgerMetrics metrics,
    ILogger<OutboxDispatcher> logger)
{
    private readonly OutboxOptions _options = options.Value;

    /// <summary>Identifies this dispatcher in <c>LockedBy</c>; unique per instance, also within one process.</summary>
    public string InstanceId { get; } = $"{Environment.MachineName}/{Environment.ProcessId}/{Guid.NewGuid():N}";

    /// <summary>Claims and publishes one batch. Returns the number of messages claimed.</summary>
    public async Task<int> DispatchBatchAsync(CancellationToken cancellationToken)
    {
        var batch = await ClaimBatchAsync(cancellationToken);

        foreach (var message in batch)
        {
            try
            {
                await PublishAsync(message, cancellationToken);
                await MarkProcessedAsync(message, cancellationToken);
                metrics.OutboxPublished();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogPublishFailed(logger, ex, message.Id, message.Type, message.Attempts);
                metrics.OutboxFailed();
                await MarkFailedAsync(message, ex, cancellationToken);
            }
        }

        return batch.Count;
    }

    private async Task<List<OutboxMessage>> ClaimBatchAsync(CancellationToken cancellationToken)
    {
        var leaseMs = (int)_options.LeaseDuration.TotalMilliseconds;

        // Times come from the database clock (SYSDATETIMEOFFSET) so that leases are compared on one clock,
        // whatever the clock skew between API instances.
        var claimed = await db.OutboxMessages
            .FromSql($"""
                WITH batch AS (
                    SELECT TOP ({_options.BatchSize}) *
                    FROM OutboxMessages WITH (UPDLOCK, READPAST, ROWLOCK)
                    WHERE ProcessedAt IS NULL
                      AND Attempts < {_options.MaxAttempts}
                      AND (NextAttemptAt IS NULL OR NextAttemptAt <= SYSDATETIMEOFFSET())
                      AND (LockedUntil IS NULL OR LockedUntil < SYSDATETIMEOFFSET())
                    ORDER BY OccurredAt
                )
                UPDATE batch
                SET LockedBy = {InstanceId},
                    LockedUntil = DATEADD(millisecond, {leaseMs}, SYSDATETIMEOFFSET()),
                    Attempts = Attempts + 1
                OUTPUT inserted.*
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        // OUTPUT returns rows in no particular order; publish oldest first.
        return [.. claimed.OrderBy(m => m.OccurredAt)];
    }

    private async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var type = OutboxMessageTypes.Resolve(message.Type)
            ?? throw new InvalidOperationException($"Unknown outbox message type '{message.Type}'.");
        var payload = JsonSerializer.Deserialize(message.Payload, type, OutboxJson.Options)
            ?? throw new InvalidOperationException($"Outbox message {message.Id} has an empty payload.");

        // With RabbitMQ publisher confirms (MassTransit's default) this completes only once the broker has
        // accepted the message. The outbox id becomes the MessageId: the consumers' deduplication key.
        await publisher.Publish(payload, type, context => context.MessageId = message.Id, cancellationToken);
    }

    private async Task MarkProcessedAsync(OutboxMessage message, CancellationToken cancellationToken) =>
        await db.OutboxMessages
            .Where(m => m.Id == message.Id && m.LockedBy == InstanceId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.ProcessedAt, clock.GetUtcNow())
                    .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
                    .SetProperty(m => m.LastError, (string?)null),
                cancellationToken);

    private async Task MarkFailedAsync(OutboxMessage message, Exception exception, CancellationToken cancellationToken)
    {
        var error = $"{exception.GetType().Name}: {exception.Message}";
        if (error.Length > OutboxMessage.MaxErrorLength)
        {
            error = error[..OutboxMessage.MaxErrorLength];
        }

        var delay = TimeSpan.FromTicks(Math.Min(
            _options.MaxRetryDelay.Ticks,
            _options.BaseRetryDelay.Ticks * (long)Math.Pow(2, Math.Max(0, message.Attempts - 1))));

        // Release the lease right away; NextAttemptAt (not the lease) decides when it is tried again.
        await db.OutboxMessages
            .Where(m => m.Id == message.Id && m.LockedBy == InstanceId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.LastError, error)
                    .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
                    .SetProperty(m => m.NextAttemptAt, clock.GetUtcNow() + delay),
                CancellationToken.None); // record the failure even if we are shutting down
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing outbox message {MessageId} ({MessageType}) failed on attempt {Attempt}")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception, Guid messageId, string messageType, int attempt);
}
