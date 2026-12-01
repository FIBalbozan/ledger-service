# ADR 0003: Idempotency keys stored in the same transaction as the entry

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Clients retry: after a timeout, a dropped connection or a crash, they cannot know whether their `POST /transfers`
was applied. Without protection, a retry moves the money twice. Duplicates may also arrive **concurrently**
(a client retrying aggressively, or a load balancer replaying a request).

## Decision

- `POST /transactions`, `POST /transfers` and `POST /transactions/{id}/reverse` **require** an `Idempotency-Key`
  header (1–255 visible ASCII characters, typically a UUID). Missing → `400 idempotency_key_required`.
- An `IdempotencyRecords` table stores, per key: a request **fingerprint**, the response status, the exact JSON body,
  the `Location`, the created entry id and a timestamp. The key is the primary key.
- The record is inserted **in the same `SaveChanges` / database transaction** as the journal entry, its balances
  and its outbox message.
- Each attempt starts by looking the key up:
  - found, same fingerprint → **replay** the stored status, body and `Location` byte for byte, with
    `Idempotent-Replayed: true`; nothing is written;
  - found, different fingerprint → **422 `idempotency_key_reused`**;
  - not found → do the work and insert the record.
- **Concurrent duplicates** are resolved by the primary key, not by the lookup: two requests can both miss the
  lookup, but only one INSERT can succeed. SQL Server makes the second INSERT wait on the first transaction's key
  lock; when that commits, the second gets a duplicate-key error, reads the now-committed record and replays it.
- The fingerprint is SHA-256 of method + lower-cased path + the **bound request object re-serialized** with the API's
  JSON settings. Different whitespace, property order or an omitted optional field therefore do not count as a
  different request; any change of meaning does. The path makes "same key, other endpoint/other transaction" a
  mismatch.
- Only successful (2xx) outcomes are stored.

## Why 422 for a reused key, not 409?

The request itself is wrong: it reuses a key for a different operation, and resending it unchanged will never
succeed. That is what 422 expresses. The IETF draft *The Idempotency-Key HTTP Header Field* uses the same split:
422 for key reuse with a different payload, 409 for "a request with this key is still being processed". The
second case cannot happen here, because there is no "in progress" state (see below).

## Why in the same transaction?

The alternative, "insert a pending record, do the work, update the record", creates a state that outlives
crashes: a pending record with no entry (or an entry whose record still says pending) needs timeouts, recovery
and a 409 for concurrent requests. Writing record and entry atomically means they are always both present or
both absent. The cost is that a concurrent duplicate briefly waits on a lock instead of getting an immediate 409.

## Why not middleware?

A generic middleware could cache any response, but it cannot join the business transaction, so it would be back to
the pending-state problem. Idempotency is implemented inside `PostingService`, where the transaction is.

## Why store only successful outcomes?

A rejected request (e.g. `insufficient_funds`) may legitimately succeed later, after the account was funded.
Storing the rejection would force the client to invent a new key for what is the same operation. The trade-off:
the same key can produce a 422 now and a 201 later. Some APIs (e.g. Stripe) store errors too; for a ledger, I
prefer "a key maps to at most one committed money movement".

## Consequences

- Positive: retries are safe; the guarantee comes from a database constraint and is proven by tests with 20
  parallel identical requests (exactly one entry, identical bodies) and 20 parallel different requests with one key
  (one entry, 19 × 422).
- Positive: replays are byte-identical because the first response and every replay are written from the stored JSON.
- Negative: the table grows forever until a retention job deletes old records (index on `CreatedAt` is ready;
  typical retention 24 h – 7 days).
- Negative: the key alone is the primary key. With authenticated clients it must become `(ClientId, Key)` so that
  two clients cannot collide.
