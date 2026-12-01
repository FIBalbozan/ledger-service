# ADR 0004: Hand-written transactional outbox with a lease-based dispatcher

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Other services need to know when money moved (`TransactionPosted`). Publishing to RabbitMQ directly from the
request has two failure modes, because the database and the broker cannot share a transaction:

- commit, then publish → a crash in between loses the event (the entry exists, nobody hears about it);
- publish, then commit → a failed commit announces an entry that never existed.

## Decision

**Transactional outbox:**

- Every committed entry writes an `OutboxMessages` row (`TransactionPosted` JSON) in the **same `SaveChanges`** as
  the entry, so the event exists exactly when the entry exists. Rejected or replayed requests write nothing.
- The message type is stored as a stable logical name (`TransactionPosted`) and serialized with outbox-specific
  JSON options, so renaming a class or changing the public API's JSON settings cannot strand stored messages.

**Dispatcher** (`OutboxDispatcher`, run by a `BackgroundService` in every API instance):

1. **Claim** a batch with one short, auto-committed statement:

   ```sql
   WITH batch AS (
       SELECT TOP (@batchSize) * FROM OutboxMessages WITH (UPDLOCK, READPAST, ROWLOCK)
       WHERE ProcessedAt IS NULL AND Attempts < @maxAttempts
         AND (NextAttemptAt IS NULL OR NextAttemptAt <= SYSDATETIMEOFFSET())
         AND (LockedUntil  IS NULL OR LockedUntil  <  SYSDATETIMEOFFSET())
       ORDER BY OccurredAt)
   UPDATE batch SET LockedBy = @instance,
                    LockedUntil = DATEADD(millisecond, @lease, SYSDATETIMEOFFSET()),
                    Attempts = Attempts + 1
   OUTPUT inserted.*;
   ```

2. **Publish** each message through MassTransit with `MessageId = outbox id`. RabbitMQ publisher confirms mean the
   call returns only once the broker has accepted the message.
3. **Mark** it `ProcessedAt` (only if this instance still owns the lease). On failure: store `LastError`, release
   the lease and set `NextAttemptAt` with exponential backoff. After `MaxAttempts` the message is **parked** and
   the readiness check reports Degraded.

The loop polls every second when idle and immediately again when it found work.

## Locking approach (multiple API instances)

- `UPDLOCK` + `READPAST`: while one instance's claim statement touches a row, another instance's claim **skips** it
  instead of waiting, so instances never claim the same message and never block each other.
- The **lease** (`LockedBy`, `LockedUntil`) keeps the rows owned after the claim statement commits. No database
  transaction or lock is held while talking to the broker.
- If an instance dies mid-batch, its lease expires and another instance picks the messages up.
- Lease times use the **database clock** (`SYSDATETIMEOFFSET()`), so clock skew between instances does not matter.

## Delivery guarantees

- **At-least-once.** If the process dies after the broker confirmed a publish but before `ProcessedAt` was
  written, the message is published again after the lease expires, with the **same MessageId**. Exactly-once would
  need a transaction spanning SQL Server and RabbitMQ, which does not exist.
- **Consumers deduplicate** by MessageId. The sample consumer inserts an inbox row (`ProcessedMessages`, PK =
  MessageId) as the first statement of the transaction that applies its side effects; a concurrent or later
  duplicate fails on the primary key and is acknowledged without being applied.
- **No ordering guarantee** across batches, instances or retries. Consumers that care must use `PostedAt` /
  `TransactionId` and tolerate reordering.

## Alternatives considered

### MassTransit's built-in EF Core outbox

MassTransit (8.x) ships a transactional outbox for EF Core: with the *bus outbox* enabled, messages published from a
scope that uses the `DbContext` are written to MassTransit's outbox tables in the same `SaveChanges`, and a hosted
delivery service forwards them to the broker. It also offers a *consumer inbox* for deduplication.

| | Hand-written (this project) | MassTransit EF outbox |
|---|---|---|
| Code to own | ~300 lines (half of it comments), plus tests | Configuration only |
| Transparency | One table, one SQL claim statement, explainable end to end | Several MassTransit tables and internal delivery logic |
| Coupling | Plain table, any publisher could read it | Schema and behaviour owned by MassTransit |
| Features | Leases, backoff, parking, health check, metrics: exactly what is needed | Inbox for consumers, message headers, cleanup of delivered messages, battle-tested edge cases |
| Licensing | No dependency on future MassTransit versions | MassTransit v9+ is commercial; staying on 8.x is fine today |

**Why hand-written here:** this is a portfolio project whose purpose is to show and explain the mechanism; the
guarantees are tested explicitly (exactly-once publish under concurrent dispatchers, lease expiry, duplicate delivery
applied once). **In a production team** I would seriously consider MassTransit's outbox and inbox to avoid owning
this code, unless the team needs the transparency or wants to stay independent of MassTransit's evolution.

### Change data capture / log tailing (e.g. Debezium on SQL Server CDC)

No polling and strict commit order, but much more infrastructure. Overkill for one service.

## Consequences

- Positive: an entry and its event can never disagree; the API keeps accepting postings while the broker is down
  (messages queue in the table).
- Positive: safe with any number of API instances; no long transactions.
- Negative: publish latency up to one polling interval (1 s) when idle.
- Negative: processed messages accumulate until a retention job deletes them (filtered index keeps the dispatcher
  fast meanwhile).
- Negative: consumers must deduplicate and must not assume ordering.
