using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Ledger.Api.ErrorHandling;
using Ledger.Api.Persistence;
using Ledger.Api.Persistence.Configurations;
using Ledger.Domain;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Features.Accounts;

/// <summary>One posting on an account statement.</summary>
/// <param name="BalanceEffect">Signed effect on the account balance: positive on the account's normal side.</param>
public sealed record StatementLineResponse(
    Guid TransactionId,
    DateTimeOffset PostedAt,
    string Description,
    EntryDirection Direction,
    long Amount,
    long BalanceEffect,
    Guid? ReversalOfTransactionId);

/// <param name="NextCursor">Pass as <c>cursor</c> to get the next (older) page; null on the last page.</param>
public sealed record AccountStatementResponse(Guid AccountId, IReadOnlyList<StatementLineResponse> Items, string? NextCursor);

/// <summary>
/// Reads an account's postings, newest first, with keyset (cursor) pagination.
/// </summary>
/// <remarks>
/// Offset paging (<c>SKIP n</c>) gets slower the deeper you page and skips or repeats rows when new postings
/// arrive between requests. Keyset paging instead continues "after the last row seen", using the line's
/// database-assigned <c>Sequence</c>, which is unique and monotonic; each page is one index seek on
/// <c>IX_JournalLines_AccountId_Sequence</c>. The cursor is opaque to clients so the key can change later.
/// </remarks>
internal static class AccountStatement
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;

    public static async Task<AccountStatementResponse?> ReadAsync(
        LedgerDbContext db, Guid accountId, int? limit, string? cursor, CancellationToken cancellationToken)
    {
        var pageSize = limit ?? DefaultPageSize;
        if (pageSize is < 1 or > MaxPageSize)
        {
            throw ApiException.BadRequest(ApiErrors.InvalidPageSize, $"limit must be between 1 and {MaxPageSize}.");
        }

        var before = cursor is null ? (long?)null : DecodeCursor(cursor);

        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var lines = db.JournalLines.AsNoTracking().Where(l => l.AccountId == accountId);
        if (before is { } sequence)
        {
            lines = lines.Where(l => EF.Property<long>(l, JournalLineConfiguration.Sequence) < sequence);
        }

        // Fetch one extra row to know whether there is a next page without a COUNT query.
        var rows = await lines
            .OrderByDescending(l => EF.Property<long>(l, JournalLineConfiguration.Sequence))
            .Take(pageSize + 1)
            .Join(
                db.JournalEntries,
                l => l.EntryId,
                e => e.Id,
                (l, e) => new
                {
                    Sequence = EF.Property<long>(l, JournalLineConfiguration.Sequence),
                    l.Direction,
                    l.Amount,
                    EntryId = e.Id,
                    e.PostedAt,
                    e.Description,
                    e.ReversalOfEntryId,
                })
            .OrderByDescending(r => r.Sequence)
            .ToListAsync(cancellationToken);

        var page = rows.Take(pageSize).ToList();
        var nextCursor = rows.Count > pageSize ? EncodeCursor(page[^1].Sequence) : null;

        var items = page
            .Select(r => new StatementLineResponse(
                r.EntryId, r.PostedAt, r.Description, r.Direction, r.Amount, account.SignedEffect(r.Direction, r.Amount), r.ReversalOfEntryId))
            .ToList();

        return new AccountStatementResponse(accountId, items, nextCursor);
    }

    private static string EncodeCursor(long sequence) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(sequence.ToString(CultureInfo.InvariantCulture)));

    private static long DecodeCursor(string cursor)
    {
        try
        {
            var text = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor));
            if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var sequence) && sequence > 0)
            {
                return sequence;
            }
        }
        catch (FormatException)
        {
            // fall through to the error below
        }

        throw ApiException.BadRequest(ApiErrors.InvalidCursor, "The cursor is not valid. Use the nextCursor value from a previous page.");
    }
}
