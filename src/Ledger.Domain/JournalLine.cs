namespace Ledger.Domain;

/// <summary>
/// One posting of a journal entry: an amount debited or credited to one account.
/// The currency is not stored per line; it belongs to the entry, which makes
/// "all lines share one currency" true by construction.
/// </summary>
public sealed class JournalLine
{
    internal JournalLine(Guid entryId, int lineNumber, Guid accountId, EntryDirection direction, long amount)
    {
        EntryId = entryId;
        LineNumber = lineNumber;
        AccountId = accountId;
        Direction = direction;
        Amount = amount;
    }

    public Guid EntryId { get; }

    /// <summary>1-based position within the entry; together with <see cref="EntryId"/> it identifies the line.</summary>
    public int LineNumber { get; }

    public Guid AccountId { get; }

    public EntryDirection Direction { get; }

    /// <summary>Always positive, in minor units. The direction carries the sign.</summary>
    public long Amount { get; }
}

/// <summary>Input for one line when creating a journal entry.</summary>
public readonly record struct PostingLine(Guid AccountId, EntryDirection Direction, long Amount)
{
    public static PostingLine Debit(Guid accountId, long amount) => new(accountId, EntryDirection.Debit, amount);

    public static PostingLine Credit(Guid accountId, long amount) => new(accountId, EntryDirection.Credit, amount);
}
