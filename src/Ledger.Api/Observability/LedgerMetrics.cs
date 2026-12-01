using System.Diagnostics.Metrics;

namespace Ledger.Api.Observability;

/// <summary>
/// Business-level metrics of the ledger. Infrastructure metrics (HTTP, SQL client, runtime, MassTransit)
/// come from the OpenTelemetry instrumentations; these answer "what is the ledger doing?".
/// </summary>
internal sealed class LedgerMetrics
{
    public const string MeterName = "Ledger.Api";

    private readonly Counter<long> _entriesPosted;
    private readonly Counter<long> _postingRetries;
    private readonly Counter<long> _idempotentReplays;
    private readonly Counter<long> _outboxPublished;
    private readonly Counter<long> _outboxFailures;

    public LedgerMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _entriesPosted = meter.CreateCounter<long>("ledger.entries.posted", "{entry}", "Journal entries committed.");
        _postingRetries = meter.CreateCounter<long>("ledger.posting.retries", "{retry}", "Posting attempts retried after a concurrency conflict or deadlock.");
        _idempotentReplays = meter.CreateCounter<long>("ledger.idempotency.replays", "{request}", "Requests answered from a stored idempotent response.");
        _outboxPublished = meter.CreateCounter<long>("ledger.outbox.published", "{message}", "Outbox messages confirmed by the broker.");
        _outboxFailures = meter.CreateCounter<long>("ledger.outbox.failures", "{message}", "Outbox publish attempts that failed.");
    }

    public void EntryPosted(bool isReversal) =>
        _entriesPosted.Add(1, new KeyValuePair<string, object?>("ledger.entry.kind", isReversal ? "reversal" : "entry"));

    public void PostingRetried(string reason) =>
        _postingRetries.Add(1, new KeyValuePair<string, object?>("ledger.retry.reason", reason));

    public void IdempotentReplay() => _idempotentReplays.Add(1);

    public void OutboxPublished() => _outboxPublished.Add(1);

    public void OutboxFailed() => _outboxFailures.Add(1);
}
