using System.Data;
using Ledger.Api.Persistence;
using Ledger.Domain;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Features.Reconciliation;

public sealed record ReconciliationReport(
    bool IsConsistent,
    DateTimeOffset CheckedAt,
    int AccountsChecked,
    IReadOnlyList<BalanceMismatch> Mismatches,
    IReadOnlyList<TrialBalance> TrialBalances);

/// <summary>An account whose cached balance differs from the sum of its postings.</summary>
public sealed record BalanceMismatch(Guid AccountId, string Code, long CachedBalance, long ComputedBalance);

/// <summary>Total debits and credits of all postings in one currency; they must be equal.</summary>
public sealed record TrialBalance(string Currency, long TotalDebits, long TotalCredits, bool IsBalanced);

/// <summary>
/// Verifies the ledger's two consistency rules from the raw postings:
/// every cached account balance equals the sum of its lines, and per currency total debits equal total credits.
/// </summary>
/// <remarks>
/// All reads run in one SNAPSHOT transaction, so they see the same committed point in time even while
/// postings continue; under READ COMMITTED a posting committed between the two queries would show up as a
/// false mismatch. Snapshot readers take no shared locks, so reconciliation does not block posting.
/// It aggregates in SQL but holds one row per account in memory; for millions of accounts it would be
/// done in SQL or as a batch job instead.
/// </remarks>
internal sealed class ReconciliationService(LedgerDbContext db, TimeProvider clock)
{
    public async Task<ReconciliationReport> RunAsync(CancellationToken cancellationToken)
    {
        // Open the connection ourselves so it stays the same one for the snapshot transaction and the reset below.
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            return await ReconcileInSnapshotAsync(cancellationToken);
        }
        finally
        {
            // SQL Server keeps a connection's isolation level when the connection returns to the pool (observed
            // with SQL Server 2022: the pool's connection reset does not restore it). Without this reset, the next
            // request that gets this pooled connection would silently run in SNAPSHOT: the outbox claim (READPAST)
            // would fail and posting conflicts would surface as snapshot update conflicts instead of rowversion
            // conflicts. Regression test: OutboxTests.Reconciliation_does_not_leak_snapshot_isolation_into_pooled_connections.
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL READ COMMITTED;", CancellationToken.None);
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<ReconciliationReport> ReconcileInSnapshotAsync(CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Snapshot, cancellationToken);

        var postingsByAccount = await db.JournalLines
            .GroupBy(l => l.AccountId)
            .Select(g => new
            {
                AccountId = g.Key,
                Debits = g.Sum(l => l.Direction == EntryDirection.Debit ? l.Amount : 0L),
                Credits = g.Sum(l => l.Direction == EntryDirection.Credit ? l.Amount : 0L),
            })
            .ToDictionaryAsync(x => x.AccountId, cancellationToken);

        var accounts = await db.Accounts.AsNoTracking().ToListAsync(cancellationToken);

        var trialBalances = await db.JournalLines
            .Join(db.JournalEntries, l => l.EntryId, e => e.Id, (l, e) => new { e.Currency, l.Direction, l.Amount })
            .GroupBy(x => x.Currency)
            .Select(g => new
            {
                Currency = g.Key,
                Debits = g.Sum(x => x.Direction == EntryDirection.Debit ? x.Amount : 0L),
                Credits = g.Sum(x => x.Direction == EntryDirection.Credit ? x.Amount : 0L),
            })
            .ToListAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var mismatches = new List<BalanceMismatch>();
        foreach (var account in accounts)
        {
            var computed = 0L;
            if (postingsByAccount.TryGetValue(account.Id, out var sums))
            {
                computed = account.SignedEffect(EntryDirection.Debit, sums.Debits) + account.SignedEffect(EntryDirection.Credit, sums.Credits);
            }

            if (computed != account.Balance)
            {
                mismatches.Add(new BalanceMismatch(account.Id, account.Code, account.Balance, computed));
            }
        }

        var trial = trialBalances
            .OrderBy(t => t.Currency.Code, StringComparer.Ordinal)
            .Select(t => new TrialBalance(t.Currency.Code, t.Debits, t.Credits, t.Debits == t.Credits))
            .ToList();

        return new ReconciliationReport(
            IsConsistent: mismatches.Count == 0 && trial.All(t => t.IsBalanced),
            CheckedAt: clock.GetUtcNow(),
            AccountsChecked: accounts.Count,
            Mismatches: mismatches,
            TrialBalances: trial);
    }
}
