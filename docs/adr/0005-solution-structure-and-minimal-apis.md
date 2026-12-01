# ADR 0005: Pragmatic solution structure and Minimal APIs

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

A common .NET template splits a service into Domain / Application / Infrastructure / Api projects, often with
MediatR and a generic repository. For a single service of this size, most of that structure is ceremony: files
move between projects without any boundary being enforced that matters.

## Decision

Projects:

| Project | Purpose | Rule |
|---|---|---|
| `Ledger.Domain` | Entities and invariants (`Account`, `JournalEntry`, `Currency`, `Money`) | **No package references at all**, enforced by an architecture test |
| `Ledger.Contracts` | Message contracts shared with consumers | Primitive types only, no reference to the domain |
| `Ledger.Api` | Endpoints, application services (`PostingService`, ...), EF Core persistence, outbox | Organised by **feature folders** (`Features/Transactions`, `Features/Outbox`, ...) |
| `Ledger.ServiceDefaults` | Logging and telemetry shared by API and consumer | |
| `Ledger.SampleConsumer` | Example downstream service | Own database; depends only on Contracts |

- **No MediatR:** an endpoint calls an application service (or `DbContext` for simple reads) directly. In-process
  messaging would add indirection without solving a problem this service has; cross-cutting concerns are handled
  by ASP.NET Core (exception handler, request logging) and by `PostingService` (transaction, retry, idempotency).
- **No generic repository over EF Core:** `DbContext` already is a unit of work and `DbSet` a repository; wrapping
  them hides useful features (`ExecuteUpdate`, `AsNoTracking`, raw SQL for the outbox claim) behind a weaker API.
- **Minimal APIs** (with `MapGroup` and `TypedResults`) instead of controllers.

## Why Minimal APIs?

- Each endpoint declares exactly what it needs (route values, body, header, services) as parameters; no base class,
  no attribute routing scattered over classes.
- `TypedResults` / `Results<T1, T2>` make the possible responses part of the method signature, which the built-in
  OpenAPI generator turns into an accurate document.
- Less framework surface: no model binding conventions, filters or action selection to reason about.
- Controllers would be preferable for very large APIs that rely on MVC features (conventions, `ApiController`
  behaviour, filters across many actions); this service does not.

## Why is domain purity the boundary that matters?

The invariants (balanced entries, negative-balance rule, immutability) are the heart of a ledger. Keeping them in
a project that cannot reference EF Core, ASP.NET Core or MassTransit guarantees they are unit-testable without
infrastructure and cannot accidentally depend on it. Everything else (HTTP, persistence, messaging) changes for
infrastructure reasons and lives together in the API project, sliced by feature.

## Consequences

- Positive: few projects, short call chains, easy navigation by feature; the important rule is enforced by the
  compiler and a test.
- Negative: application services and persistence share a project, so nothing technically prevents an endpoint from
  bypassing `PostingService`. This is mitigated by convention (documented in `CLAUDE.md`) and by the fact that
  balances can only change through domain methods. If the service grew or got several entry points (API, workers,
  CLI), I would extract an Application project.
