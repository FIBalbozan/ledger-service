# Progress

## Phase checklist
- [x] **Phase 0** — Solution skeleton, repo config, docker-compose (SQL Server + RabbitMQ), CLAUDE.md, PROGRESS.md (`9429c73`)
- [x] **Phase 1** — Domain model (Account, JournalEntry, JournalLine, Currency) + unit tests (`f74c403`)
- [x] **Phase 2** — EF Core persistence, first migration, Accounts API, Testcontainers fixture (`35f2eaa`)
- [x] **Phase 3** — Journal entries, transfers, reversals, balances, optimistic concurrency + retry, reconciliation, concurrency tests (`ae5fc0d`)
- [x] **Phase 4** — Idempotency (`Idempotency-Key`) + race tests (`e0fa4c1`)
- [x] **Phase 5** — Transactional outbox, dispatcher, MassTransit/RabbitMQ, sample consumer + tests
- [ ] **Phase 6** — Serilog, health checks, OpenTelemetry, Dockerfiles, compose for API/consumer, GitHub Actions CI
- [ ] **Phase 7** — README (Mermaid diagrams, run instructions, design decisions) + ADRs in `docs/adr/`

## Current status
Public repository: https://github.com/FIBalbozan/ledger-service (`main`). Each approved phase is committed and pushed.
Phase 5 implemented: 79 unit + 69 integration tests pass (SQL Server + RabbitMQ containers); full suite green
8/8 consecutive runs; format clean. Awaiting user review before committing phase 5.

## Outbox & messaging summary (phase 5)
- `Ledger.Contracts.TransactionPosted` (primitives only). `OutboxMessages` row written in the same `SaveChanges` as
  the entry (and not for rejected or replayed requests). Logical type names (`OutboxMessageTypes`), own JSON options.
- `OutboxDispatcher.DispatchBatchAsync`: one auto-committed `UPDATE TOP(n) ... WITH (UPDLOCK, READPAST, ROWLOCK)
  ... OUTPUT inserted.*` claims a batch and sets a lease (`LockedBy`, `LockedUntil` from the DB clock, `Attempts+1`);
  publish via MassTransit with `MessageId = outbox id` (publisher confirms); then `ProcessedAt`. Failure → `LastError`,
  lease released, exponential `NextAttemptAt`; parked after `Outbox:MaxAttempts`. No DB transaction held during I/O.
- `OutboxDispatcherService`: polling loop (default 1 s when idle), enabled per instance (`Outbox:DispatcherEnabled`).
- `Ledger.SampleConsumer`: own DB; inbox `ProcessedMessages(MessageId PK)` inserted first in the transaction that
  updates `AccountActivity`; duplicate key → acknowledge and skip. `UseMessageRetry` for transient races.
- Tests: one outbox row per entry (none for rejection/replay); exactly-once publish when the dispatcher runs twice;
  4 concurrent dispatchers → no duplicates; crashed dispatcher's lease expires → published; publish-then-crash →
  delivered twice, applied once by the consumer; failing message → error, backoff, parked; end-to-end API →
  background dispatcher → RabbitMQ → consumer DB.
- Test-only fix: all test hosts share one never-disposed `ILoggerFactory` (`TestLogging`), because MassTransit's
  static `LogContext` could otherwise log into another, already disposed test host.

## Idempotency summary (phase 4)
- Required `Idempotency-Key` header (1-255 visible ASCII) on `POST /transactions`, `POST /transfers`,
  `POST /transactions/{id}/reverse`. Missing → 400 `idempotency_key_required`; malformed → 400 `invalid_idempotency_key`.
- `IdempotencyRecords` table: PK = key; fingerprint = SHA-256 of method + lower-cased path + bound request re-serialized
  with the API JSON options (formatting/property order do not matter); stored status, exact JSON body, Location,
  JournalEntryId, CreatedAt.
- Written in the same `SaveChanges` as the entry → no "in progress" state. Each attempt first looks the key up:
  same fingerprint → replay (same status/body/Location + `Idempotent-Replayed: true`); different → 422
  `idempotency_key_reused`. Concurrent duplicates: the loser's INSERT waits on the winner's key lock, then gets a
  duplicate-key error → reads the committed record → replay.
- Only successful (201) outcomes are stored: a rejected request (e.g. insufficient funds) can be retried with the
  same key once the cause is fixed.
- First response and replays are written by the same `StoredJsonResult`, so bodies are byte-identical.
- Tests: replay, canonical-body replay, reuse with different payload / other endpoint (422), reversal retry replays
  instead of 409, rejected request not remembered, header validation, 20 parallel identical requests → 1 entry,
  20 parallel different requests with one key → 1 entry + 19 × 422.

## Transactions, balances & concurrency summary (phase 3)
- Endpoints: `POST /transactions`, `GET /transactions/{id}`, `POST /transactions/{id}/reverse`, `POST /transfers`,
  `GET /accounts/{id}/entries?limit=&cursor=`, `GET /reconciliation`.
- `PostingService`: load accounts → domain `ApplyTo` → add entry → one `SaveChanges` (entry, lines and balances in one
  DB transaction). On `DbUpdateConcurrencyException` (stale `rowversion`) or deadlock (1205): clear the change tracker
  and redo the whole unit of work; bounded by `Posting:MaxAttempts` (default 5), exponential backoff with full jitter.
  Exhausted → 409 `concurrency_conflict` + `Retry-After`.
- Reversal: filtered unique index guarantees "at most once" (race → 409 `transaction_already_reversed`). An extra
  existence check, run *after* loading the accounts, gives the correct 409 on retries instead of `insufficient_funds`.
- Statement: keyset pagination on a DB-assigned `Sequence` identity column of `JournalLines` (shadow property), index
  `(AccountId, Sequence DESC) INCLUDE (EntryId, Direction, Amount)`; opaque base64url cursor.
- Reconciliation: per-account cached vs computed balance + per-currency trial balance, read in one SNAPSHOT
  transaction (`ALLOW_SNAPSHOT_ISOLATION ON` set by migration).
- Error handling unified in `ApiExceptionHandler`: `DomainException` → 422, `ApiException` → its status,
  escaped `DbUpdateConcurrencyException` → 409.
- Concurrency tests: 50 parallel transfers from one account (exactly 10 of 100 succeed out of 1,000, 40 get 422);
  50 parallel with enough funds (no lost update); opposite-direction transfers (deadlock-prone); 20 parallel reversals
  (exactly one wins); small retry budget (409s leave no trace). Each checks reconciliation and entry counts.

## Persistence & API summary (phase 2)
- `LedgerDbContext` maps the domain directly (no separate persistence models). Get-only properties are mapped
  explicitly; EF uses constructor binding; `JournalEntry` has a private materialization constructor and lines
  are loaded into the `_lines` field.
- Column choices: `bigint` amounts, `char(3)` currency (value converter), enums as `varchar` strings,
  `rowversion` shadow property `RowVersion` on `Accounts`, check constraint `Amount > 0`.
- Indexes: unique `Accounts.Code`; filtered unique `JournalEntries.ReversalOfEntryId` (reverse at most once);
  `JournalLines(AccountId, EntryId) INCLUDE (Direction, Amount)` for statements/reconciliation;
  unique `JournalLines(EntryId, AccountId)`.
- Migrations: `src/Ledger.Api/Persistence/Migrations`; applied on startup only when `Database:ApplyMigrationsOnStartup`.
- Errors: `DomainException` → 422 (`DomainExceptionHandler`); malformed JSON / missing / unknown fields → 400;
  not found → 404; duplicate code → 409 (caught unique violation, no pre-check). All with `errorCode` + `traceId`.
- JSON is strict: `RespectNullableAnnotations`, `RespectRequiredConstructorParameters`, `UnmappedMemberHandling.Disallow`,
  enums as strings only.
- Tests: one SQL Server container per test assembly (xUnit v3 assembly fixture), a fresh database per test.

## Domain model summary (phase 1)
- `Currency`: ISO 4217 code + minor units from a small supported table (incl. JPY=0, KWD=3). Invalid codes cannot be constructed.
- `Money.MaxAmount` = 2^53-1: per-line limit so JavaScript clients never lose precision.
- `Account.Open(...)`: validated code (`^[A-Z0-9._-]{1,32}$`), name, type, currency. Balance in **normal-balance convention**
  (positive = on the account type's normal side). Balance only changes through `JournalEntry.ApplyTo`.
- `JournalEntry.Create(...)`: immutable; invariants checked in the factory (2-100 lines, amounts in range, one line per account,
  debits == credits, non-blank description). Currency lives on the entry, so lines cannot mix currencies.
- `JournalEntry.ApplyTo(accounts)`: two-phase — validates every line (currency match, negative-balance rule, overflow) before
  mutating any balance, so a rejected entry leaves all accounts untouched.
- `JournalEntry.CreateReversal(...)`: swaps directions, sets `ReversalOfEntryId`; reversing a reversal is rejected.
  "Reversed at most once" needs DB state → filtered unique index on `ReversalOfEntryId` (phase 3).
- Errors: `DomainException` with stable codes in `DomainErrors` (mapped to ProblemDetails later).

## Decisions taken
| Decision | Choice | Reason (short) |
|---|---|---|
| Target framework | `net11.0` (SDK 11.0.100) | Latest installed SDK, as requested. STS release — note in README. |
| API style | Minimal APIs | Less ceremony, `TypedResults` give accurate OpenAPI, built-in validation in .NET 10+. |
| Structure | Domain / Contracts / Api / SampleConsumer | Domain purity is the boundary that matters; separate Application/Infrastructure projects add ceremony at this size. |
| Test runner | Microsoft Testing Platform (`global.json`) | xUnit v3 4.x requires it on the .NET 10+ SDK; VSTest packages removed. |
| Assertions | Shouldly | FluentAssertions v8+ is commercially licensed. |
| Messaging | MassTransit 8.x | v9 is commercially licensed; v8 is Apache-2.0. |
| Local ports | SQL 14333, AMQP 5673, RabbitMQ UI 15673, API 5080 | Avoid clashes with other local projects. |
| Field naming | `_camel` instance, `s_camel` mutable static, PascalCase `static readonly` | dotnet/runtime conventions, enforced via `.editorconfig`. |
| Idempotency key location | Separate `IdempotencyRecords` table, not a column on `JournalEntry` | Keeps the domain entry free of transport concerns; the record also stores the response for replay (phase 4). |
| Row version | EF Core shadow property `RowVersion` on `Account` | Concurrency token is a persistence concern; keeps the domain pure. |
| SQL Server image | `2022-latest` in compose and Testcontainers | Same engine locally and in tests. |
| Globalization | `InvariantGlobalization` removed | `Microsoft.Data.SqlClient` does not support invariant mode. Phase 6 Docker image must include ICU (e.g. chiseled `-extra`). |
| Duplicate detection | Catch unique-index violation, no pre-check | Check-then-insert races; the index is the single source of truth. |
| Domain error status | 422 | 400 = syntactically invalid request; 422 = well-formed but breaks a business rule (RFC 9110). |
| Unknown account in an entry | 422 `unknown_account` | The request body references it; 404 is for the resource in the URL. |
| Statement paging | Keyset on `JournalLines.Sequence` | Constant cost per page, no gaps/duplicates as new postings arrive; Guid order in SQL Server is not time order. |
| Reconciliation isolation | SNAPSHOT | Consistent point-in-time read without blocking postings. |
| Transfer currency | Required in the request | The client states the currency it intends; a mismatch is rejected rather than inferred. |
| GitHub | Public repo `FIBalbozan/ledger-service`; push after each approved commit | User asked to follow progress on GitHub (2026-12-01). |

| Idempotency key scope | Key alone is the PK | One key = one operation; with auth it would become (ClientId, Key). |
| Key reuse with different payload | 422 | IETF Idempotency-Key draft: 422 for reuse, 409 for "still processing" (impossible here). |
| Which outcomes are stored | Only 2xx | Business rejections may succeed later (e.g. after funding); storing them would block a valid retry. |

| Outbox locking | Lease (LockedBy/LockedUntil) claimed with UPDLOCK+READPAST | Short claim statement, no lock held during broker I/O, crash recovery by lease expiry. |
| Outbox trigger | Polling | Simple and loss-proof; latency ≤ polling interval. |
| Outbox vs MassTransit EF outbox | Hand-written | Show the mechanism explicitly; comparison goes in the README (phase 7). |
| Consumer dedup | Inbox table, insert-first in the same transaction | Concurrent redeliveries collide on the PK instead of racing a SELECT. |

## Open decisions
- Retention: no purge job yet for `IdempotencyRecords` and processed `OutboxMessages` (indexes ready). Candidate: phase 6.
- Dead (parked) outbox messages have no admin endpoint yet; visible in the table only.
