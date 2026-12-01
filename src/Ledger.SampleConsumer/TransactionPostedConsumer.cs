using Ledger.Contracts;
using Ledger.SampleConsumer.Persistence;
using MassTransit;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ledger.SampleConsumer;

/// <summary>
/// Example downstream service: keeps a per-account posting counter. Deliveries are at-least-once, so it
/// deduplicates by MessageId with an inbox table.
/// </summary>
/// <remarks>
/// The inbox row is inserted <em>first</em>, inside the transaction that applies the side effects. If the same
/// message is being handled concurrently (e.g. a redelivery to a second instance), the second INSERT waits for
/// the first transaction and then fails with a duplicate key: the message is acknowledged without being
/// applied again. Checking "was it processed?" with a SELECT first would race.
/// </remarks>
public sealed partial class TransactionPostedConsumer(
    ConsumerDbContext db,
    TimeProvider clock,
    ILogger<TransactionPostedConsumer> logger) : IConsumer<TransactionPosted>
{
    public async Task Consume(ConsumeContext<TransactionPosted> context)
    {
        var messageId = context.MessageId
            ?? throw new InvalidOperationException("TransactionPosted without a MessageId cannot be deduplicated.");
        var ct = context.CancellationToken;
        var now = clock.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        db.ProcessedMessages.Add(new ProcessedMessage { MessageId = messageId, MessageType = nameof(TransactionPosted), ProcessedAt = now });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2627 or 2601 } sql
                                           && sql.Message.Contains(ConsumerDbContext.ProcessedMessagesPrimaryKey, StringComparison.Ordinal))
        {
            LogDuplicate(logger, messageId, context.Message.TransactionId);
            return; // the transaction is rolled back on dispose; the message is acknowledged
        }

        foreach (var line in context.Message.Lines)
        {
            // Atomic increment; insert when the account is new. A concurrent first insert for the same account
            // fails with a duplicate key, and the message retry policy re-runs the whole message.
            var updated = await db.AccountActivity
                .Where(a => a.AccountId == line.AccountId)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(a => a.PostingCount, a => a.PostingCount + 1)
                        .SetProperty(a => a.LastTransactionId, context.Message.TransactionId)
                        .SetProperty(a => a.UpdatedAt, now),
                    ct);

            if (updated == 0)
            {
                db.AccountActivity.Add(new AccountActivity
                {
                    AccountId = line.AccountId,
                    PostingCount = 1,
                    LastTransactionId = context.Message.TransactionId,
                    UpdatedAt = now,
                });
                await db.SaveChangesAsync(ct);
            }
        }

        await transaction.CommitAsync(ct);
        LogApplied(logger, messageId, context.Message.TransactionId, context.Message.Lines.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipped duplicate message {MessageId} for transaction {TransactionId}")]
    private static partial void LogDuplicate(ILogger logger, Guid messageId, Guid transactionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applied message {MessageId} for transaction {TransactionId} ({LineCount} lines)")]
    private static partial void LogApplied(ILogger logger, Guid messageId, Guid transactionId, int lineCount);
}
