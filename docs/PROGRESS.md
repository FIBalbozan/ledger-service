# Progress

## Phase checklist
- [x] **Phase 0** — Solution skeleton, repo config, docker-compose (SQL Server + RabbitMQ), CLAUDE.md, PROGRESS.md
- [ ] **Phase 1** — Domain model (Account, JournalEntry, JournalLine, Currency) + unit tests
- [ ] **Phase 2** — EF Core persistence, first migration, Accounts API, Testcontainers fixture
- [ ] **Phase 3** — Journal entries, transfers, reversals, balances, optimistic concurrency + retry, reconciliation, concurrency tests
- [ ] **Phase 4** — Idempotency (`Idempotency-Key`) + race tests
- [ ] **Phase 5** — Transactional outbox, dispatcher, MassTransit/RabbitMQ, sample consumer + tests
- [ ] **Phase 6** — Serilog, health checks, OpenTelemetry, Dockerfiles, compose for API/consumer, GitHub Actions CI
- [ ] **Phase 7** — README (Mermaid diagrams, run instructions, design decisions) + ADRs in `docs/adr/`

## Current status
Phase 0 implemented and verified; awaiting user review before the first commit.
`docker compose up -d --wait` verified: SQL Server 2022 (16.0.4325.4, Developer) and RabbitMQ 4.4.1 both healthy;
host ports 14333/5673 reachable and the management API answers on 15673 with the `ledger` user.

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

## Open decisions
- None blocking. Revisit SQL Server 2022 vs 2025 image when writing the Testcontainers fixture (phase 2).
