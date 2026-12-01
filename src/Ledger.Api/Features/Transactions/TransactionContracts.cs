using Ledger.Domain;

namespace Ledger.Api.Features.Transactions;

/// <summary>Request body of <c>POST /transactions</c>.</summary>
/// <param name="Description">What the entry represents, 1-500 characters.</param>
/// <param name="Currency">ISO 4217 code; every account in the entry must use it.</param>
/// <param name="Lines">2-100 lines; total debits must equal total credits.</param>
public sealed record PostTransactionRequest(string Description, string Currency, IReadOnlyList<PostingLineRequest> Lines);

/// <param name="AccountId">Account to post to (each account at most once per entry).</param>
/// <param name="Direction">Debit or Credit.</param>
/// <param name="Amount">Positive amount in minor units (e.g. cents).</param>
public sealed record PostingLineRequest(Guid AccountId, EntryDirection Direction, long Amount);

/// <summary>Request body of <c>POST /transfers</c>: moves money between two accounts of the same currency.</summary>
/// <param name="FromAccountId">Account that is credited (money leaves it, for asset accounts).</param>
/// <param name="ToAccountId">Account that is debited (money arrives, for asset accounts).</param>
/// <param name="Amount">Positive amount in minor units.</param>
/// <param name="Currency">ISO 4217 code; must match both accounts. Stated explicitly so a client cannot move money in a currency it did not intend.</param>
/// <param name="Description">Optional; defaults to "Transfer".</param>
public sealed record TransferRequest(Guid FromAccountId, Guid ToAccountId, long Amount, string Currency, string? Description = null);

/// <summary>Optional request body of <c>POST /transactions/{id}/reverse</c>.</summary>
/// <param name="Description">Optional; defaults to "Reversal of {id}".</param>
public sealed record ReverseTransactionRequest(string? Description = null);

public sealed record TransactionResponse(
    Guid Id,
    string Description,
    string Currency,
    DateTimeOffset PostedAt,
    Guid? ReversalOfTransactionId,
    long TotalAmount,
    IReadOnlyList<TransactionLineResponse> Lines)
{
    public static TransactionResponse From(JournalEntry entry) => new(
        entry.Id,
        entry.Description,
        entry.Currency.Code,
        entry.PostedAt,
        entry.ReversalOfEntryId,
        entry.TotalAmount,
        [.. entry.Lines.OrderBy(l => l.LineNumber).Select(l => new TransactionLineResponse(l.LineNumber, l.AccountId, l.Direction, l.Amount))]);
}

public sealed record TransactionLineResponse(int LineNumber, Guid AccountId, EntryDirection Direction, long Amount);
