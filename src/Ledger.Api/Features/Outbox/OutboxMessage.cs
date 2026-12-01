namespace Ledger.Api.Features.Outbox;

/// <summary>
/// A message waiting to be published, written in the same database transaction as the change it describes
/// (the "transactional outbox"). Either both the journal entry and its message are committed, or neither is,
/// so a posted entry can never be silently left unannounced, and a rolled-back one is never announced.
/// </summary>
internal sealed class OutboxMessage
{
    public const int MaxErrorLength = 2000;

    public OutboxMessage(Guid id, string type, string payload, DateTimeOffset occurredAt)
    {
        Id = id;
        Type = type;
        Payload = payload;
        OccurredAt = occurredAt;
    }

    /// <summary>Also used as the broker MessageId, so consumers can deduplicate redeliveries.</summary>
    public Guid Id { get; private set; }

    /// <summary>Logical message type, e.g. <c>TransactionPosted</c> (see <see cref="OutboxMessageTypes"/>).</summary>
    public string Type { get; private set; }

    /// <summary>The message serialized as JSON.</summary>
    public string Payload { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Set once the broker confirmed the publish. Null = still pending.</summary>
    public DateTimeOffset? ProcessedAt { get; private set; }

    /// <summary>Number of times a dispatcher claimed the message (incremented at claim time).</summary>
    public int Attempts { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>Earliest time of the next attempt after a failure (backoff). Null = as soon as possible.</summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }

    /// <summary>Lease: while in the future, the dispatcher in <see cref="LockedBy"/> owns the message.</summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    public string? LockedBy { get; private set; }
}
