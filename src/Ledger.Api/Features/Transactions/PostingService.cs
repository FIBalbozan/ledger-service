using Ledger.Api.ErrorHandling;
using Ledger.Api.Persistence;
using Ledger.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ledger.Api.Features.Transactions;

/// <summary>
/// Posts journal entries: loads the accounts, lets the domain validate and apply the entry, and saves the
/// entry together with the new balances in one database transaction (a single <c>SaveChanges</c>).
/// </summary>
/// <remarks>
/// <para>
/// Concurrency is optimistic: each account carries a <c>rowversion</c>, and EF adds
/// <c>WHERE RowVersion = @read</c> to every balance UPDATE. If another request changed one of the accounts
/// in between, the UPDATE matches no row, EF throws <see cref="DbUpdateConcurrencyException"/>, the whole
/// transaction rolls back, and the unit of work is re-run from scratch on fresh data. The balance check
/// (e.g. "must not go negative") is therefore always made against the balance that is actually committed.
/// </para>
/// <para>
/// Retries are bounded (<see cref="PostingOptions.MaxAttempts"/>) and spaced with exponential backoff and
/// full jitter, so that requests which collided once do not collide again in lockstep. Deadlock victims
/// (SQL error 1205) are retried the same way.
/// </para>
/// </remarks>
internal sealed partial class PostingService(
    LedgerDbContext db,
    TimeProvider clock,
    IOptions<PostingOptions> options,
    ILogger<PostingService> logger)
{
    private const int DeadlockVictim = 1205;
    private const string ReversalIndex = "IX_JournalEntries_ReversalOfEntryId";

    private readonly PostingOptions _options = options.Value;

    public Task<JournalEntry> PostAsync(string description, Currency currency, IReadOnlyCollection<PostingLine> lines, CancellationToken cancellationToken) =>
        ExecuteWithRetryAsync(
            async ct =>
            {
                var entry = JournalEntry.Create(description, currency, lines, clock.GetUtcNow());
                var accounts = await LoadAccountsAsync(entry, ct);
                entry.ApplyTo(accounts);
                db.JournalEntries.Add(entry);
                return entry;
            },
            cancellationToken);

    public Task<JournalEntry> ReverseAsync(Guid entryId, string? description, CancellationToken cancellationToken) =>
        ExecuteWithRetryAsync(
            async ct =>
            {
                var original = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == entryId, ct)
                    ?? throw ApiException.NotFound(ApiErrors.TransactionNotFound, $"Transaction {entryId} does not exist.");

                var reversal = original.CreateReversal(clock.GetUtcNow(), description);
                var accounts = await LoadAccountsAsync(reversal, ct);

                // This check is not the guard against double reversal (the unique index is: two requests can both
                // pass it). It gives the right error when a retry runs after another reversal committed; otherwise
                // the retry would fail on the already-moved balances with a misleading insufficient_funds.
                // It must run AFTER the accounts are read: the winner's commit is atomic, so if the account read
                // already saw it, this later read sees the reversal row too.
                if (await db.JournalEntries.AnyAsync(e => e.ReversalOfEntryId == entryId, ct))
                {
                    throw AlreadyReversed();
                }

                reversal.ApplyTo(accounts);
                db.JournalEntries.Add(reversal);
                return reversal;
            },
            cancellationToken);

    private async Task<List<Account>> LoadAccountsAsync(JournalEntry entry, CancellationToken cancellationToken)
    {
        var accountIds = entry.Lines.Select(l => l.AccountId).ToList();
        var accounts = await db.Accounts.Where(a => accountIds.Contains(a.Id)).ToListAsync(cancellationToken);

        var missing = accountIds.Except(accounts.Select(a => a.Id)).ToList();
        if (missing.Count > 0)
        {
            throw ApiException.Unprocessable(
                ApiErrors.UnknownAccount,
                "The entry references unknown accounts",
                $"Unknown account(s): {string.Join(", ", missing)}.");
        }

        return accounts;
    }

    private async Task<JournalEntry> ExecuteWithRetryAsync(Func<CancellationToken, Task<JournalEntry>> unitOfWork, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var entry = await unitOfWork(cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                return entry;
            }
            catch (DbUpdateException ex) when (IsRetryable(ex) && attempt < _options.MaxAttempts)
            {
                // Forget everything tracked in this attempt; the next one re-reads current balances.
                db.ChangeTracker.Clear();
                var delay = Backoff(attempt);
                LogRetry(logger, attempt, _options.MaxAttempts, delay.TotalMilliseconds, ex is DbUpdateConcurrencyException ? "concurrency conflict" : "deadlock");
                await Task.Delay(delay, clock, cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation(ReversalIndex))
            {
                // Two reversals of the same entry raced: the filtered unique index lets exactly one commit.
                throw AlreadyReversed();
            }
        }
    }

    private static ApiException AlreadyReversed() => ApiException.Conflict(
        ApiErrors.TransactionAlreadyReversed,
        "Transaction already reversed",
        "The transaction has already been reversed.");

    private static bool IsRetryable(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException
        || exception.InnerException is SqlException { Number: DeadlockVictim };

    /// <summary>"Full jitter": a random delay between 0 and min(MaxDelay, BaseDelay * 2^attempt).</summary>
    private TimeSpan Backoff(int attempt)
    {
        var ceiling = Math.Min(_options.MaxDelay.TotalMilliseconds, _options.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt));
        return TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * ceiling);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Posting conflict on attempt {Attempt}/{MaxAttempts} ({Reason}); retrying in {DelayMs:F0} ms")]
    private static partial void LogRetry(ILogger logger, int attempt, int maxAttempts, double delayMs, string reason);
}
