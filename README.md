# Ledger Service

[![CI](https://github.com/FIBalbozan/ledger-service/actions/workflows/ci.yml/badge.svg)](https://github.com/FIBalbozan/ledger-service/actions/workflows/ci.yml)

A **double-entry ledger service** in C# / .NET 11: accounts, immutable balanced journal entries, transfers and
reversals, cached balances protected by optimistic concurrency, idempotent POSTs, and a transactional outbox that
publishes events to RabbitMQ.

It is a portfolio project. The goal is not many features but a small service where the hard parts of moving money
are done correctly, tested against real infrastructure, and explained:

- **Correct money:** integer minor units, entries that always balance, no overdrafts, immutable history.
- **Correct under concurrency:** 50 parallel transfers from one account never lose an update or overdraw it.
- **Safe retries:** the same `Idempotency-Key` never moves money twice, even when duplicates arrive at once.
- **Reliable events:** an entry and its `TransactionPosted` event are committed together; delivery is at-least-once
  and consumers deduplicate.

## Contents

- [Quick start](#quick-start)
- [Example requests](#example-requests)
- [Architecture](#architecture)
- [Domain model](#domain-model)
- [API](#api)
- [Design decisions](#design-decisions)
- [How it works (sequence diagrams)](#how-it-works)
- [Testing](#testing)
- [Observability](#observability)
- [Trade-offs and limitations](#trade-offs-and-limitations)
- [What I would do next](#what-i-would-do-next)
- [Project layout](#project-layout)
- [License](#license)

## Quick start

Requirements: Docker (Docker Desktop with Linux containers). Nothing else; everything builds inside containers.

```bash
docker compose up --build -d
```

This starts SQL Server, RabbitMQ, the API and the sample consumer (compose project `ledger`). Migrations run on
startup. Then:

| What | Where |
|---|---|
| API reference (Scalar) | http://localhost:5080/scalar |
| OpenAPI document | http://localhost:5080/openapi/v1.json |
| Readiness | http://localhost:5080/health/ready |
| RabbitMQ management | http://localhost:15673 (`ledger` / `ledger`) |

Host ports avoid the usual defaults (SQL Server on `14333`, AMQP on `5673`) so they do not clash with other local
projects; all of them can be changed in a `.env` file (see `.env.example`). Credentials are development-only
defaults.

With traces and metrics in the [Aspire dashboard](https://learn.microsoft.com/dotnet/aspire/fundamentals/dashboard/standalone)
(http://localhost:18888):

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://aspire-dashboard:18889 docker compose --profile observability up --build -d
```

Stop with `docker compose down` (add `-v` to delete the data volumes).

### Running from source

Requires the .NET 11 SDK.

```bash
docker compose up -d sqlserver rabbitmq          # infrastructure only
dotnet run --project src/Ledger.Api --launch-profile http   # http://localhost:5080/scalar
dotnet run --project src/Ledger.SampleConsumer   # optional
dotnet test --solution Ledger.slnx               # all tests (Docker must be running)
```

## Example requests

Amounts are integers in **minor units** (`12500` EUR = 125.00 EUR). Every request that creates a journal entry needs
an `Idempotency-Key`. The examples use bash with `curl`, `jq` and `uuidgen`; the same flow (without any tools) is in
[`src/Ledger.Api/Ledger.Api.http`](src/Ledger.Api/Ledger.Api.http) for VS Code / Rider / Visual Studio, and every
endpoint can be tried from the Scalar UI.

```bash
API=http://localhost:5080

# 1. Open two accounts: an equity account (owner's capital) and a customer wallet.
EQUITY=$(curl -s -X POST $API/accounts -H 'Content-Type: application/json' \
  -d '{"code":"EQUITY-OWNER","name":"Owner equity","type":"Equity","currency":"EUR"}' | jq -r .id)
WALLET=$(curl -s -X POST $API/accounts -H 'Content-Type: application/json' \
  -d '{"code":"WALLET-ALICE","name":"Alice wallet","type":"Asset","currency":"EUR"}' | jq -r .id)

# 2. Fund the wallet: debit wallet, credit equity (a two-line entry).
KEY=$(uuidgen)
curl -i -X POST $API/transfers -H 'Content-Type: application/json' -H "Idempotency-Key: $KEY" \
  -d "{\"fromAccountId\":\"$EQUITY\",\"toAccountId\":\"$WALLET\",\"amount\":12500,\"currency\":\"EUR\"}"
# -> 201 Created

# 3. Retry with the same key: same 201 and body, header "Idempotent-Replayed: true", no new entry.
curl -i -X POST $API/transfers -H 'Content-Type: application/json' -H "Idempotency-Key: $KEY" \
  -d "{\"fromAccountId\":\"$EQUITY\",\"toAccountId\":\"$WALLET\",\"amount\":12500,\"currency\":\"EUR\"}"

# 4. Balance and statement (newest first, cursor-paged).
curl -s $API/accounts/$WALLET/balance
# {"accountId":"...","currency":"EUR","currencyMinorUnits":2,"normalSide":"Debit","balance":12500}
curl -s "$API/accounts/$WALLET/entries?limit=20"

# 5. A multi-line entry: a 100.00 sale plus 21.00 VAT, paid into the wallet.
#    (needs Revenue and Liability accounts; lines must balance)
curl -s -X POST $API/transactions -H 'Content-Type: application/json' -H "Idempotency-Key: $(uuidgen)" -d '{
  "description": "Sale #1001",
  "currency": "EUR",
  "lines": [
    { "accountId": "<wallet id>",  "direction": "Debit",  "amount": 12100 },
    { "accountId": "<sales id>",   "direction": "Credit", "amount": 10000 },
    { "accountId": "<vat id>",     "direction": "Credit", "amount": 2100 }
  ]}'

# 6. Correct a mistake: post the reversal (entries are never updated or deleted).
curl -s -X POST $API/transactions/<transaction id>/reverse -H "Idempotency-Key: $(uuidgen)"

# 7. Check that cached balances equal the postings and debits equal credits.
curl -s $API/reconciliation
```

Errors are [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) problem responses with a stable `errorCode`:

```json
{
  "type": "https://tools.ietf.org/html/rfc4918#section-11.2",
  "title": "The request violates a business rule",
  "status": 422,
  "detail": "Account EQUITY-OWNER does not allow a negative balance (balance 12500, posting Debit 20000).",
  "errorCode": "insufficient_funds",
  "traceId": "00-dd1f213007c5b77b81eb881a0bc0b1f2-5c1183fc2f1287a7-03"
}
```

## Architecture

```mermaid
flowchart LR
    client([Client]) -->|"HTTP + Idempotency-Key"| endpoints

    subgraph api["Ledger.Api (any number of instances)"]
        endpoints["Minimal API endpoints"] --> posting["PostingService<br/>retry + idempotency"]
        posting --> domain["Ledger.Domain<br/>invariants"]
        dispatcher["OutboxDispatcher<br/>BackgroundService"]
    end

    posting -->|"one transaction: entry, lines, balances,<br/>idempotency record, outbox row"| sql[("SQL Server<br/>ledger database")]
    dispatcher -->|"claim batch with a lease"| sql
    dispatcher -->|"publish TransactionPosted<br/>MessageId = outbox id"| rabbit{{RabbitMQ}}
    rabbit -->|"at least once"| consumer["Ledger.SampleConsumer<br/>inbox deduplication"]
    consumer --> consumerdb[("SQL Server<br/>consumer database")]
    api -.->|"OTLP traces and metrics (optional)"| dashboard["Aspire dashboard"]
```

| Project | Responsibility |
|---|---|
| `Ledger.Domain` | Accounts, journal entries, currencies and every invariant. **No package references at all** (enforced by a test). |
| `Ledger.Contracts` | `TransactionPosted` message contract shared with consumers. |
| `Ledger.Api` | Minimal API endpoints, `PostingService`, EF Core persistence and migrations, idempotency, outbox dispatcher, health checks. Organised by feature folders. |
| `Ledger.ServiceDefaults` | Serilog and OpenTelemetry setup shared by the API and the consumer. |
| `Ledger.SampleConsumer` | Example downstream service with its own database. |

## Domain model

**Accounts** have a type, a currency, a cached `Balance` and an `AllowNegativeBalance` flag.
The balance is kept in the type's **normal-balance convention**: it grows on the side where that type normally
increases, so a positive balance always means "normal".

| Type | Normal side | A debit... | A credit... |
|---|---|---|---|
| Asset, Expense | Debit | increases | decreases |
| Liability, Equity, Revenue | Credit | decreases | increases |

So a wallet (Asset) funded from owner equity shows +125.00 on both accounts, and the accounting equation
*Assets + Expenses = Liabilities + Equity + Revenue* holds (a property test checks it over 1,000 random entries).

**Journal entries** are created only through `JournalEntry.Create`, which enforces in the domain model:

- at least 2 and at most 100 lines; amounts > 0 and ≤ 2^53 − 1 minor units;
- total debits == total credits;
- one currency per entry (the currency belongs to the entry, so lines cannot disagree), matching every account;
- each account at most once per entry.

Entries are **immutable**: there is no update or delete. A mistake is corrected with a **reversal**: a new entry with
the same lines and opposite directions, linked to the original. An entry can be reversed once (unique index), and a
reversal cannot itself be reversed.

`JournalEntry.ApplyTo(accounts)` validates every line (currency, negative-balance rule, overflow) **before** changing
any balance, so a rejected entry never leaves an account half-updated.

## API

| Method | Path | Description |
|---|---|---|
| `POST` | `/accounts` | Open an account. Duplicate code → 409. |
| `GET` | `/accounts/{id}` | Account details. |
| `GET` | `/accounts/{id}/balance` | Cached balance, currency and its minor units. |
| `GET` | `/accounts/{id}/entries?limit=&cursor=` | Postings of the account, newest first, keyset-paged. |
| `POST` | `/transactions` | Post a balanced journal entry. **Requires `Idempotency-Key`.** |
| `GET` | `/transactions/{id}` | A journal entry with its lines. |
| `POST` | `/transactions/{id}/reverse` | Post the reversal of an entry. **Requires `Idempotency-Key`.** |
| `POST` | `/transfers` | Convenience: a two-line entry between two accounts. **Requires `Idempotency-Key`.** |
| `GET` | `/reconciliation` | Cached vs computed balances and per-currency trial balance. |
| `GET` | `/health/live`, `/health/ready` | Liveness and readiness. |

| Status | When | Example `errorCode` |
|---|---|---|
| 400 | Malformed request: bad JSON, missing or unknown fields, invalid enum, missing/invalid `Idempotency-Key`, bad cursor | `idempotency_key_required`, `invalid_cursor` |
| 404 | Resource in the URL does not exist | `account_not_found`, `transaction_not_found` |
| 409 | Conflicts with current state, or lost too many concurrency races (with `Retry-After`) | `duplicate_account_code`, `transaction_already_reversed`, `concurrency_conflict` |
| 422 | Well-formed but breaks a business rule | `unbalanced_entry`, `insufficient_funds`, `currency_mismatch`, `unknown_account`, `idempotency_key_reused` |

JSON input is deliberately strict: unknown properties (a typo such as `allowNegative`), `null` in non-nullable fields
and enums sent as numbers are rejected with 400 rather than silently defaulted.

## Design decisions

Each decision has an ADR in [`docs/adr`](docs/adr) with the context, alternatives and consequences.

### Money: `long` minor units — [ADR 0001](docs/adr/0001-money-representation.md)

Exact integer arithmetic with no scale ambiguity; rounding can only happen where code explicitly decides it.
`decimal` would be exact too, but allows hidden fractions of a cent and different scales for equal values.
The 2^53 − 1 cap keeps every amount exactly representable for JavaScript clients. Overflow is `checked`.

### Concurrency: optimistic, `rowversion`, bounded retries — [ADR 0002](docs/adr/0002-optimistic-concurrency.md)

A posting reads its accounts without locks and writes everything in one `SaveChanges`; balance UPDATEs are
conditional on the `rowversion` read. A conflict rolls back and re-runs the whole unit of work (up to 5 attempts,
exponential backoff with full jitter); exhausted retries return 409. Pessimistic locking (`UPDLOCK`) would serialize
contention better on hot accounts but holds locks for the whole operation and is easy to forget on one code path.

### Idempotency: key stored in the same transaction — [ADR 0003](docs/adr/0003-idempotency.md)

The `Idempotency-Key`, a request fingerprint and the exact response are written in the same transaction as the
entry, so there is never an "in progress" state. Concurrent duplicates are settled by the key's **primary key**: the
second INSERT waits for the first transaction and then fails with a duplicate key, after which it replays the
winner's response. Same key + different payload → **422** (following the IETF Idempotency-Key draft, which reserves
409 for requests still in progress, a state that cannot occur here).

### Transactional outbox — [ADR 0004](docs/adr/0004-transactional-outbox.md)

Every entry writes an `OutboxMessages` row in the same transaction. A background dispatcher in each API instance
claims batches with one `UPDATE TOP(n) ... WITH (UPDLOCK, READPAST)` that sets a **lease** (`LockedBy`,
`LockedUntil`), publishes through MassTransit with `MessageId = outbox id`, then marks the row processed. Instances
skip each other's rows instead of blocking, no transaction is held during broker I/O, and a crashed instance's lease
simply expires. Failures are recorded with exponential backoff; messages are parked after 10 attempts.

#### Hand-written outbox vs MassTransit's EF Core outbox

MassTransit can do this itself: with its EF Core *bus outbox*, messages published inside a `DbContext` scope are
stored in MassTransit tables in the same `SaveChanges` and forwarded by a hosted delivery service; its *consumer
inbox* deduplicates on the consuming side.

| | Hand-written (here) | MassTransit EF outbox |
|---|---|---|
| Code to own | ~300 lines (half of it comments) + tests | Configuration only |
| Transparency | One table, one claim statement, explainable end to end | Several framework tables, internal delivery logic |
| Coupling | Plain table and SQL; MassTransit is only the publishing client | Schema and behaviour owned by MassTransit |
| Features | Leases, backoff, parking, health check, metrics | Consumer inbox, headers, cleanup, many edge cases already handled |
| Licensing | Independent of future MassTransit versions | v9+ is commercial; v8 (used here) is Apache-2.0 |

I wrote it by hand because the point of this project is to show and test the mechanism (concurrent dispatchers,
lease expiry, duplicate delivery). In a production team I would seriously consider MassTransit's outbox and inbox to
avoid owning this code.

### Structure and Minimal APIs — [ADR 0005](docs/adr/0005-solution-structure-and-minimal-apis.md)

The boundary that matters is a dependency-free domain, enforced by the compiler and a test; everything else lives
in the API project, sliced by feature. No MediatR and no generic repository: endpoints call `PostingService` or
`DbContext` directly. Minimal APIs with `TypedResults` keep endpoints small and make the response types visible to
the OpenAPI generator.

### Smaller decisions

- **Reconciliation** reads in one **SNAPSHOT** transaction, so all queries see the same point in time without
  blocking postings. Afterwards the connection's isolation level is reset to READ COMMITTED, because SQL Server keeps
  it on pooled connections. This bug was found by running the full stack in compose; a regression test covers it.
- **Statements** use **keyset pagination** on a database-assigned line sequence (one index seek per page, no gaps or
  duplicates while new postings arrive). Guid ids are not used for ordering: SQL Server sorts `uniqueidentifier` by its
  last bytes.
- **Errors**: 400 for malformed requests, 422 for business-rule violations (RFC 9110), 409 for state conflicts, all as
  ProblemDetails with `errorCode` and `traceId`.
- **Uniqueness races** (account code, reversal, idempotency key, consumer inbox) are always settled by a unique index,
  never by check-then-insert.

## How it works

### Posting a transfer

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as API (PostingService)
    participant D as SQL Server
    C->>A: POST /transfers with Idempotency-Key
    A->>D: look up the key in IdempotencyRecords
    D-->>A: not found
    A->>D: SELECT the accounts (with RowVersion)
    A->>A: JournalEntry.Create and ApplyTo (invariants, negative-balance rule)
    A->>D: one transaction: INSERT entry and lines, UPDATE accounts WHERE RowVersion = read value, INSERT idempotency record, INSERT outbox row
    alt an account changed since it was read
        D-->>A: 0 rows updated, rolled back (DbUpdateConcurrencyException)
        A->>A: wait (backoff with jitter), then retry from the key lookup
    else committed
        D-->>A: OK
        A-->>C: 201 Created with the stored JSON body
    end
```

### Two requests with the same key at the same time

```mermaid
sequenceDiagram
    participant R1 as Request 1
    participant R2 as Request 2 (same key)
    participant D as SQL Server
    R1->>D: look up key: not found
    R2->>D: look up key: not found
    R1->>D: INSERT idempotency record (takes the key lock), entry, balances
    R2->>D: INSERT idempotency record
    Note over R2,D: blocked by R1's key lock
    R1->>D: COMMIT
    D-->>R2: duplicate key error, R2 rolls back
    R2->>D: read the committed record
    Note over R2: replay R1's status, body and Location
```

If request 2 instead hits a stale account first, it retries, and its next key lookup finds the record. Either way
exactly one entry exists.

### Publishing and consuming events

```mermaid
sequenceDiagram
    participant O as OutboxDispatcher (instance A)
    participant D as SQL Server
    participant R as RabbitMQ
    participant S as SampleConsumer
    participant SD as Consumer DB
    O->>D: UPDATE TOP(n) WITH (UPDLOCK, READPAST) SET LockedBy, LockedUntil OUTPUT inserted.*
    D-->>O: claimed batch (other instances skip these rows)
    loop each message
        O->>R: publish TransactionPosted (MessageId = outbox id)
        R-->>O: publisher confirm
        O->>D: set ProcessedAt (only if the lease is still ours)
    end
    R->>S: deliver (at least once)
    S->>SD: BEGIN, INSERT ProcessedMessages(MessageId)
    alt first delivery
        S->>SD: update AccountActivity, COMMIT
    else duplicate
        SD-->>S: duplicate key: roll back and acknowledge without applying
    end
```

## Testing

152 tests: 79 unit tests and 73 integration tests. The integration tests run against **real SQL Server and
RabbitMQ** in containers (Testcontainers): one container of each per test run, a fresh database per test.

```bash
dotnet test --solution Ledger.slnx                      # everything (Docker must be running)
dotnet test --project tests/Ledger.Domain.Tests         # unit tests only, no Docker
```

Highlights:

| Area | What is proven |
|---|---|
| Domain | Every invariant (balanced, single currency, positive amounts, limits, overflow), normal-side arithmetic for all types, rejected entries change nothing, accounting equation over 1,000 random entries, domain has no package dependencies |
| Concurrency | 50 parallel transfers of 100 from an account holding 1,000 → exactly 10 succeed, 40 get 422, final balance 0; 50 parallel with enough funds → no lost update; A→B and B→A in parallel → no deadlock surfaces, totals correct; 20 parallel reversals → exactly one; with a small retry budget, failures return 409 and leave no trace. Each scenario ends with a clean reconciliation. |
| Idempotency | Replay is byte-identical; differently formatted equal bodies replay; reuse with another payload or endpoint → 422; rejected requests are not remembered; **20 parallel identical requests → one entry**; 20 parallel different requests with one key → one entry and 19 × 422 |
| Outbox | One outbox row per entry (none for rejections/replays); dispatcher run twice publishes once; **4 concurrent dispatchers publish every message exactly once**; a crashed dispatcher's lease expires; a message published twice is **applied once** by the consumer; failures back off and park; end to end through the background dispatcher to the consumer database |
| API & operations | Status codes and error codes, strict JSON, keyset paging, reconciliation detecting a corrupted balance, health checks, migrations in sync with the model |

CI ([`.github/workflows/ci.yml`](.github/workflows/ci.yml)) runs format verification, a Release build and all tests
on every push and pull request, and builds both Docker images.

## Observability

- **Logs:** Serilog to stdout, compact JSON outside Development with trace and span ids (`@tr`, `@sp`), one line per
  request (`HTTP POST /transfers responded 201 in 12.3 ms`).
- **Traces and metrics:** OpenTelemetry for ASP.NET Core, HttpClient, SqlClient, MassTransit and the runtime, exported
  over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. Business metrics (meter `Ledger.Api`):
  `ledger.entries.posted`, `ledger.posting.retries` (by reason), `ledger.idempotency.replays`,
  `ledger.outbox.published`, `ledger.outbox.failures`.
- **Health:** `/health/live` checks nothing but the process (a database outage should not restart every instance).
  `/health/ready` checks SQL Server, the MassTransit bus and the outbox; the outbox check is **Degraded** (still 200)
  when the oldest pending message is older than 5 minutes or messages are parked.

## Trade-offs and limitations

- **Hot accounts:** optimistic concurrency degrades under heavy contention on a single account (many retries, some
  409s). See ADR 0002 for the alternatives.
- **At-least-once events, no ordering:** consumers must deduplicate and must not rely on order.
- **Polling outbox:** up to one second of publish latency when idle.
- **Unbounded tables:** idempotency records and processed outbox messages are never deleted yet.
- **No authentication or authorization**; `/reconciliation` would be an admin-only endpoint.
- **Single-currency entries only**; FX would need explicit conversion entries through FX accounts.
- **Migrations run on startup** for the one-command local experience; with many instances they should run once
  from the deployment pipeline (EF migration bundle).
- **.NET 11 is an STS release**; for long-lived production use I would target the current LTS.
- **Small hard-coded currency table** instead of ISO 4217 reference data.

## What I would do next

1. Retention jobs for `IdempotencyRecords` and processed `OutboxMessages`, plus an admin endpoint to inspect and
   requeue parked messages.
2. Authentication (JWT / OAuth 2.0 client credentials) and scoping idempotency keys per client (`(ClientId, Key)`).
3. Balance history: running balance in statements and "balance as of" queries.
4. Pessimistic locking or account sharding for known hot accounts, chosen per account.
5. Outbox: wake the dispatcher right after a commit instead of only polling; per-account ordering if a consumer needs it.
6. Migration bundle in CI/CD, container image publishing, and load tests (e.g. k6) to measure contention limits.
7. Contract tests for `TransactionPosted` and versioning rules for message evolution.

## Project layout

```
src/
  Ledger.Domain/            entities and invariants, no dependencies
  Ledger.Contracts/         TransactionPosted message contract
  Ledger.Api/
    Features/               Accounts, Transactions, Idempotency, Outbox, Reconciliation
    Persistence/            DbContext, entity configurations, migrations
    Observability/          metrics and health checks
    ErrorHandling/          ProblemDetails mapping
  Ledger.ServiceDefaults/   Serilog + OpenTelemetry setup
  Ledger.SampleConsumer/    example consumer with inbox deduplication
tests/
  Ledger.Domain.Tests/      unit tests
  Ledger.IntegrationTests/  Testcontainers: SQL Server + RabbitMQ
docs/
  adr/                      architecture decision records
```

**Tech stack:** .NET 11, ASP.NET Core Minimal APIs, EF Core 11 (SQL Server 2022), MassTransit 8 (RabbitMQ 4),
Serilog, OpenTelemetry, Scalar, xUnit v3, Shouldly, Testcontainers, Docker Compose, GitHub Actions.
MassTransit stays on 8.x (Apache-2.0) because v9 is commercially licensed; Shouldly is used instead of
FluentAssertions (commercial since v8).

## License

[MIT](LICENSE) © 2026 Ferhat Balbozan
