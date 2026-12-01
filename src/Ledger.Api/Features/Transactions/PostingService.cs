using System.Text.Json;
using Ledger.Api.ErrorHandling;
using Ledger.Api.Features.Idempotency;
using Ledger.Api.Features.Outbox;
using Ledger.Api.Observability;
using Ledger.Api.Persistence;
using Ledger.Api.Persistence.Configurations;
using Ledger.Domain;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ledger.Api.Features.Transactions;

/// <summary>
/// Posts journal entries: loads the accounts, lets the domain validate and apply the entry, and saves the
/// entry, the new balances and the idempotency record in one database transaction (a single <c>SaveChanges</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Concurrency</b> is optimistic: each account carries a <c>rowversion</c>, and EF adds
/// <c>WHERE RowVersion = @read</c> to every balance UPDATE. If another request changed one of the accounts
/// in between, the UPDATE matches no row, EF throws <see cref="DbUpdateConcurrencyException"/>, the whole
/// transaction rolls back, and the unit of work is re-run from scratch on fresh data. The balance check
/// (e.g. "must not go negative") is therefore always made against the balance that is actually committed.
/// Retries are bounded (<see cref="PostingOptions.MaxAttempts"/>) and spaced with exponential backoff and
/// full jitter. Deadlock victims (SQL error 1205) are retried the same way.
/// </para>
/// <para>
/// <b>Idempotency</b>: every attempt first looks the key up; a stored result is replayed (same fingerprint)
/// or rejected with 422 (different fingerprint). Otherwise the record is inserted in the same transaction as
/// the entry. Two concurrent requests with the same key can both miss the lookup, but only one can insert the
/// primary key: SQL Server makes the second INSERT wait on the first one's key lock and then fail with a
/// duplicate-key error once it commits. The loser then reads the winner's record and replays it. So the
/// guarantee comes from the unique key, not from the lookup ("check then insert" alone would race).
/// </para>
/// </remarks>
internal sealed partial class PostingService(
    LedgerDbContext db,
    TimeProvider clock,
    IOptions<PostingOptions> options,
    IOptions<JsonOptions> jsonOptions,
    LedgerMetrics metrics,
    ILogger<PostingService> logger)
{
    private const int DeadlockVictim = 1205;
    private const string ReversalIndex = "IX_JournalEntries_ReversalOfEntryId";

    private readonly PostingOptions _options = options.Value;
    private readonly JsonSerializerOptions _json = jsonOptions.Value.SerializerOptions;

    public Task<IdempotentResponse> PostAsync(
        string description,
        Currency currency,
        IReadOnlyCollection<PostingLine> lines,
        IdempotencyContext idempotency,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            async ct =>
            {
                var entry = JournalEntry.Create(description, currency, lines, clock.GetUtcNow());
                var accounts = await LoadAccountsAsync(entry, ct);
                entry.ApplyTo(accounts);
                db.JournalEntries.Add(entry);
                return entry;
            },
            idempotency,
            cancellationToken);

    public Task<IdempotentResponse> ReverseAsync(
        Guid entryId,
        string? description,
        IdempotencyContext idempotency,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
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
            idempotency,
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

    private async Task<IdempotentResponse> ExecuteAsync(
        Func<CancellationToken, Task<JournalEntry>> unitOfWork,
        IdempotencyContext idempotency,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (await FindStoredResponseAsync(idempotency, cancellationToken) is { } stored)
                {
                    metrics.IdempotentReplay();
                    return stored;
                }

                var entry = await unitOfWork(cancellationToken);
                var response = StoreResponse(entry, idempotency);
                AddOutboxMessage(entry);

                // Entry, lines, balances, idempotency record and outbox message: one SaveChanges, one transaction.
                await db.SaveChangesAsync(cancellationToken);
                metrics.EntryPosted(isReversal: entry.ReversalOfEntryId is not null);
                return response;
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation(IdempotencyRecordConfiguration.PrimaryKeyName))
            {
                // A concurrent request with the same key committed first (we waited on its key lock).
                // Its record is committed now, so this lookup cannot miss.
                db.ChangeTracker.Clear();
                metrics.IdempotentReplay();
                return await FindStoredResponseAsync(idempotency, cancellationToken)
                    ?? throw new InvalidOperationException("Duplicate idempotency key reported but no record found.", ex);
            }
            catch (DbUpdateException ex) when (IsRetryable(ex) && attempt < _options.MaxAttempts)
            {
                // Forget everything tracked in this attempt; the next one re-reads current balances
                // (and first re-checks the idempotency key, in case a duplicate request won the race).
                db.ChangeTracker.Clear();
                var delay = Backoff(attempt);
                var reason = ex is DbUpdateConcurrencyException ? "concurrency_conflict" : "deadlock";
                metrics.PostingRetried(reason);
                LogRetry(logger, attempt, _options.MaxAttempts, delay.TotalMilliseconds, reason);
                await Task.Delay(delay, clock, cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation(ReversalIndex))
            {
                // Two reversals of the same entry raced: the filtered unique index lets exactly one commit.
                throw AlreadyReversed();
            }
        }
    }

    private async Task<IdempotentResponse?> FindStoredResponseAsync(IdempotencyContext idempotency, CancellationToken cancellationToken)
    {
        var record = await db.IdempotencyRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Key == idempotency.Key, cancellationToken);
        if (record is null)
        {
            return null;
        }

        if (record.RequestFingerprint != idempotency.Fingerprint)
        {
            // 422 rather than 409: the request itself is the problem (it reuses a key for a different payload)
            // and retrying it unchanged will never succeed. This follows the IETF Idempotency-Key draft, which
            // reserves 409 for "a request with this key is still being processed"; that state cannot occur
            // here because the record is committed together with the entry.
            throw ApiException.Unprocessable(
                ApiErrors.IdempotencyKeyReused,
                "Idempotency key reused",
                "This Idempotency-Key was already used for a different request. Use a new key for a new operation.");
        }

        return new IdempotentResponse(record.StatusCode, record.ResponseBody, record.Location, Replayed: true);
    }

    private IdempotentResponse StoreResponse(JournalEntry entry, IdempotencyContext idempotency)
    {
        var body = JsonSerializer.Serialize(TransactionResponse.From(entry), _json);
        var location = $"/transactions/{entry.Id}";
        db.IdempotencyRecords.Add(new IdempotencyRecord(
            idempotency.Key, idempotency.Fingerprint, StatusCodes.Status201Created, body, location, entry.Id, clock.GetUtcNow()));
        return new IdempotentResponse(StatusCodes.Status201Created, body, location, Replayed: false);
    }

    private void AddOutboxMessage(JournalEntry entry)
    {
        var payload = JsonSerializer.Serialize(OutboxMessageTypes.ToContract(entry), OutboxJson.Options);
        db.OutboxMessages.Add(new OutboxMessage(Guid.CreateVersion7(), OutboxMessageTypes.TransactionPosted, payload, entry.PostedAt));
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
