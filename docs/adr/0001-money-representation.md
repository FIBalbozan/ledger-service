# ADR 0001: Money as integer minor units (`long`) with an explicit currency

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

A ledger adds and compares amounts all day and must never be off by a cent. The representation has to be exact,
fast to sum, easy to store and safe to send to API clients. The options in .NET are `double`/`float`, `decimal`
and an integer count of the currency's smallest unit.

## Decision

- Every amount is a `long` holding **minor units** (cents for EUR, yen for JPY, fils for KWD), always together
  with an ISO 4217 `Currency` that knows its number of minor units (EUR 2, JPY 0, KWD 3).
- No `double`/`float` anywhere, and no `decimal` in the ledger core. Formatting (`12345` → `123.45 EUR`) is a
  presentation concern; the API returns `currencyMinorUnits` so clients can format correctly.
- A single journal line may carry at most **2^53 − 1** (`Money.MaxAmount`, ~90 trillion EUR).
- Arithmetic is `checked`: an overflow becomes a `balance_overflow` domain error instead of a silent wrap-around.
- The database column type is `bigint`.

## Why not `double`?

Binary floating point cannot represent most decimal fractions (`0.1 + 0.2 != 0.3`). Errors are tiny but they
accumulate, and in a ledger "almost balanced" is unbalanced.

## Why not `decimal`?

`decimal` is exact for decimal fractions and a reasonable choice in many systems. For the ledger core, integers
are still the better fit:

- **No scale ambiguity.** `10.5`, `10.50` and `10.500` are equal decimals with different scales; `1050` is just
  `1050`. Whether an amount has more precision than the currency allows (a third digit on EUR) cannot even be
  expressed, so it cannot slip in.
- **Rounding happens only where it is decided.** With `decimal`, a division somewhere can silently create
  fractions of a cent. With integers, any division (fees, interest, FX) must round explicitly, at a boundary,
  with a stated rule.
- **Simple and fast.** Integer addition and comparison, a fixed 8-byte `bigint` column, trivial `SUM` in SQL.
- **Same representation everywhere.** Database, domain, messages and JSON all carry the same integer.

## Consequences

- Positive: exact arithmetic, invariants such as "debits == credits" are simple integer equality, cheap storage
  and aggregation.
- Positive: the 2^53 − 1 limit guarantees that JavaScript clients (which parse JSON numbers as IEEE 754 doubles)
  never lose precision. A test proves `(long)(double)MaxAmount == MaxAmount`.
- Negative: clients must convert minor units for display; the API helps by returning the currency's minor units.
- Negative: sub-minor-unit precision (e.g. per-unit prices with 4 decimals) would need a different type at that
  boundary, converted to minor units with explicit rounding before it reaches the ledger.
- Negative: the supported currency table is small and hard-coded; a production system would load ISO 4217
  reference data.
