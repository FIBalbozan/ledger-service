# Progress

## Phase checklist
- [x] **Phase 0** — Solution skeleton, repo config, docker-compose (SQL Server + RabbitMQ), CLAUDE.md, PROGRESS.md (`9429c73`)
- [x] **Phase 1** — Domain model (Account, JournalEntry, JournalLine, Currency) + unit tests
- [ ] **Phase 2** — EF Core persistence, first migration, Accounts API, Testcontainers fixture
- [ ] **Phase 3** — Journal entries, transfers, reversals, balances, optimistic concurrency + retry, reconciliation, concurrency tests
- [ ] **Phase 4** — Idempotency (`Idempotency-Key`) + race tests
- [ ] **Phase 5** — Transactional outbox, dispatcher, MassTransit/RabbitMQ, sample consumer + tests
- [ ] **Phase 6** — Serilog, health checks, OpenTelemetry, Dockerfiles, compose for API/consumer, GitHub Actions CI
- [ ] **Phase 7** — README (Mermaid diagrams, run instructions, design decisions) + ADRs in `docs/adr/`

## Current status
Phase 1 implemented: 79 domain unit tests + 1 integration placeholder pass, `dotnet format --verify-no-changes` clean.
Awaiting user review before committing phase 1.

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
| Row version | EF Core shadow property on `Account` (planned) | Concurrency token is a persistence concern; keeps the domain pure. Revisit in phase 2. |

## Open decisions
- Revisit SQL Server 2022 vs 2025 image when writing the Testcontainers fixture (phase 2).
- EF Core mapping of domain types (private constructors / backing field `_lines`, `Currency` value converter) — phase 2.
