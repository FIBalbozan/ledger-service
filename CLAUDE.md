# CLAUDE.md — Ledger Service

Portfolio project: a production-quality **double-entry ledger service** in C#/.NET 11.
README.md explains the system for readers; design rationale lives in `docs/adr/` (add a new ADR for any decision
an interviewer could ask "why?" about, and keep README test counts and links in sync).
Code quality, tests and documentation matter more than feature count; every design decision must be explainable.
Current status, phase checklist and open decisions live in `docs/PROGRESS.md` — read it first when resuming.

## Working agreement
- Talk to the user in **Turkish**. All code, comments, commit messages, README and docs in **English**.
- Work phase by phase (see `docs/PROGRESS.md`). At the end of each phase: build, run all tests, explain the design
  decisions and trade-offs, propose a Conventional Commit message, then **stop and wait for review** before committing.
- Keep `docs/PROGRESS.md` (and this file, if conventions change) updated at the end of every phase.

## Hard limits
- Create/edit/delete files **only inside `D:\ledger-service`**. Never touch other folders on D:\ or elsewhere.
- The git repository lives in `D:\ledger-service` only.
- Docker: only touch resources of the compose project **`ledger`** and Testcontainers' own throwaway containers.
  Never run `docker system prune` or remove anything else. If Docker Desktop is not running, tell the user — no workarounds.
- No global tools or system setting changes without asking. Project-local NuGet packages and a `dotnet tool` manifest are fine.
- Remote: public repo https://github.com/FIBalbozan/ledger-service (`origin`).
- **Branch + pull request workflow** (agreed with the user on 2026-12-01; phases 0-7 were committed directly to `main`):
  - Never commit to `main` directly. Each piece of work gets a branch: `feat/...`, `fix/...`, `docs/...`, `chore/...`.
  - When the work is done and verified (build, all tests, format), ask the user, then commit (Conventional Commits),
    push the branch and open a PR to `main` with `gh pr create` (summary, design decisions, how it was tested).
  - CI runs on the PR. **Never merge a PR yourself**: the user reviews and merges. Delete merged branches only when asked.
  - No force pushes to `main`, no new repos, no other state-changing `gh` commands unless the user asks.

## Build & test
```powershell
dotnet build Ledger.slnx
dotnet test --solution Ledger.slnx          # Microsoft Testing Platform (see global.json)
dotnet test --project tests/Ledger.Domain.Tests   # unit tests only, no Docker needed
docker compose up -d sqlserver rabbitmq     # infra only: SQL Server (localhost:14333) + RabbitMQ (5673, UI 15673)
docker compose up --build -d                # whole stack: + API (localhost:5080, /scalar) + sample consumer
docker compose down                         # add -v to also drop the ledger volumes
```
Observability profile: set `OTEL_EXPORTER_OTLP_ENDPOINT=http://aspire-dashboard:18889` and run
`docker compose --profile observability up --build -d` (dashboard on localhost:18888).
CI: `.github/workflows/ci.yml` (format check, Release build, all tests, Docker image builds). Keep it green.
Integration tests use Testcontainers and need Docker Desktop running.

```powershell
dotnet tool restore                                   # local dotnet-ef (dotnet-tools.json)
dotnet ef migrations add <Name> --project src/Ledger.Api --output-dir Persistence/Migrations -- --environment Development
dotnet run --project src/Ledger.Api --launch-profile http   # http://localhost:5080, Scalar UI at /scalar (Development)
```
The `PersistenceTests.The_model_has_no_changes_missing_from_the_migrations` test fails if a model change has no migration.

## Solution layout
- `src/Ledger.Domain` — pure C#, **no package references** (enforced by `ArchitectureTests`). Entities and invariants.
- `src/Ledger.Contracts` — message contracts shared by publisher and consumers.
- `src/Ledger.ServiceDefaults` — Serilog + OpenTelemetry setup shared by the API and the consumer.
- `src/Ledger.Api` — Minimal API endpoints, application services, EF Core persistence, outbox dispatcher.
  Organised by feature folders (`Features/Accounts`, `Features/Transactions`, ...), not by technical layer.
- `src/Ledger.SampleConsumer` — worker that consumes `TransactionPosted` and deduplicates by message id.
- `tests/Ledger.Domain.Tests` — unit tests. `tests/Ledger.IntegrationTests` — Testcontainers (SQL Server + RabbitMQ).

## Conventions
- .NET 11 (`net11.0`), SDK pinned in `global.json`. Central package versions in `Directory.Packages.props`
  (never put `Version=` on a `PackageReference`). Shared MSBuild settings in `Directory.Build.props`:
  nullable on, warnings as errors, latest-recommended analyzers, code style enforced in build.
- Minimal APIs with `MapGroup` + `TypedResults`. Errors as RFC 9457 ProblemDetails.
- No MediatR, no generic repository: endpoint → application service → `DbContext`.
- Money: `long` minor units + ISO 4217 currency; never `float`/`double`, no `decimal` in the ledger core.
- Domain objects are created only through factories that enforce invariants; journal entries are immutable.
- Inject `TimeProvider` instead of using `DateTime.UtcNow`; ids are `Guid.CreateVersion7()`.
- Tests: xUnit v3 + Shouldly. Test names describe behaviour (`Underscores_are_fine_in_tests`).
  Integration tests derive from `IntegrationTest` (fresh database per test on a shared SQL Server container).
- Errors: domain rule → 422 via `DomainExceptionHandler`; API-level problems via `ApiProblems` with an `errorCode`.
- Uniqueness races are handled by catching unique-index violations (`SqlServerErrors.IsUniqueViolation`), never check-then-insert.
- Anything that changes balances goes through `PostingService` (retry on stale rowversion/deadlock, one `SaveChanges`).
  Entry-creating endpoints require `Idempotency-Key`; the record is saved in the same `SaveChanges` as the entry.
  Test helpers in `LedgerApi` send a fresh key unless a test passes one.
- Errors: domain rule → `DomainException` (422); other expected failures → `ApiException` (404/409/400/422);
  both mapped in `ErrorHandling/ApiExceptionHandler`.
- Every committed entry also writes an `OutboxMessages` row in the same `SaveChanges`; `OutboxDispatcher` publishes
  via MassTransit (8.x only — v9 is commercial). Integration tests turn the background loop off by default and call
  `OutboxDispatcher.DispatchBatchAsync` directly; `BrokerProbe` and `SampleConsumerHost` observe the real broker.
- Any code that uses SNAPSHOT (or any non-default) isolation must reset to READ COMMITTED before releasing the
  connection: SQL Server keeps the isolation level on pooled connections (see `ReconciliationService`).
- Logging: inject `ILogger<T>` and use `[LoggerMessage]` source-generated methods (analyzers enforce it).
- Test hosts must use `services.UseSharedLoggerFactory()` (MassTransit's static LogContext; see `TestLogging`).
- Concurrency tests release requests through a `TaskCompletionSource` gate; give them a large `Posting:MaxAttempts`
  when the assertion needs deterministic outcomes.
- Commits: Conventional Commits (`feat:`, `test:`, `chore:`, `docs:` ...).
