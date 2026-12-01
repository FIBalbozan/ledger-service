# Architecture Decision Records

Short records of the decisions that shape this service: the context, the decision, and its consequences.

| # | Decision |
|---|---|
| [0001](0001-money-representation.md) | Money as integer minor units (`long`) with an explicit currency |
| [0002](0002-optimistic-concurrency.md) | Optimistic concurrency with `rowversion` and bounded retries |
| [0003](0003-idempotency.md) | Idempotency keys stored in the same transaction as the entry |
| [0004](0004-transactional-outbox.md) | Hand-written transactional outbox with a lease-based dispatcher |
| [0005](0005-solution-structure-and-minimal-apis.md) | Pragmatic solution structure and Minimal APIs |
