# ADR 0002: Optimistic concurrency with `rowversion` and bounded retries

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Each account caches its balance so that reads are cheap and the "must not go negative" rule can be checked when
posting. Two requests that post to the same account at the same time must not cause a **lost update** (both read
1,000, both write their own result) and must not both pass the balance check when only one of them fits.

The two classic approaches are:

- **Pessimistic locking:** lock the account rows while reading them (`SELECT ... WITH (UPDLOCK, ROWLOCK)` inside a
  transaction), so other writers wait.
- **Optimistic concurrency:** read without locks, and make the write conditional on the row not having changed
  since it was read; on conflict, retry.

## Decision

Optimistic concurrency:

- `Accounts` has a SQL Server `rowversion` column, mapped as an EF Core shadow property and concurrency token.
  Every balance UPDATE becomes `UPDATE ... WHERE Id = @id AND RowVersion = @readVersion`.
- A posting is one unit of work: load accounts → domain validates and applies the entry → add entry, lines,
  idempotency record and outbox message → **one `SaveChanges`** (one database transaction).
- If any account changed in between, the UPDATE matches 0 rows, EF throws `DbUpdateConcurrencyException`, the
  transaction rolls back and `PostingService` re-runs the **whole** unit of work on fresh data. Deadlock victims
  (SQL error 1205) are treated the same way.
- Retries are bounded (`Posting:MaxAttempts`, default 5) with exponential backoff and **full jitter**
  (`random(0, min(cap, base · 2^attempt))`), so requests that collided once do not collide again in lockstep.
- If the attempts run out, the API returns **409 `concurrency_conflict` with `Retry-After`**. The request had no
  effect, so retrying it (with the same `Idempotency-Key`) is safe.

## Why optimistic?

- **No locks held while doing work.** Most postings touch accounts nobody else is touching at that moment; they pay
  nothing for concurrency control. Locks are only taken by the final UPDATE, for the duration of the commit.
- **Correctness does not depend on remembering to lock.** Any code path that updates an account through EF gets
  the version check automatically. With pessimistic locking, a single read without `UPDLOCK` reintroduces the bug.
- **The invariant is checked against committed data.** Because a stale read can never be written, the balance
  check that ran in the successful attempt was made against the balance that is actually committed.

## Consequences

- Positive: simple code, short transactions, high throughput for typical traffic; proven by tests that fire 50
  parallel transfers at one account (exactly the right number succeed, no lost update, balance never negative,
  reconciliation clean) and opposite-direction transfers (deadlock-prone) between two accounts.
- Negative: **hot accounts.** Under heavy contention on one account, most attempts fail and are retried; throughput
  on that account degrades and some requests may exhaust their retries (tested: they return 409 and leave no trace).
  Pessimistic locking would queue them instead.
- Negative: work done in a failed attempt is wasted (cheap here: a few reads and in-memory validation).

## When I would change it

For known hot accounts (a central clearing or fee account receiving most postings) I would either:

- switch those postings to **pessimistic locking** (`UPDLOCK` in a fixed account-id order to avoid deadlocks), or
- avoid the hotspot: shard the account into several sub-accounts, or stop maintaining its cached balance
  synchronously and derive it from the postings.

## Notes

- SQL Server `rowversion` is maintained by the database on every update; the application never sets it.
- Deadlocks between two postings that touch the same accounts in opposite order are possible because each
  holds an update lock on its first account while updating the second; they are rare, detected by SQL Server, and
  retried like a version conflict.
