namespace Ledger.Domain;

/// <summary>
/// An immutable, balanced set of postings (a "transaction"). Once created it cannot be changed or deleted;
/// mistakes are corrected by posting a reversal (<see cref="CreateReversal"/>).
/// </summary>
/// <remarks>
/// All invariants are checked in <see cref="Create"/>, so an invalid entry cannot exist in memory:
/// at least two lines, positive amounts, one line per account, a single currency, and
/// total debits equal to total credits.
/// </remarks>
public sealed class JournalEntry
{
    public const int MinLines = 2;
    public const int MaxLines = 100;
    public const int MaxDescriptionLength = 500;

    private readonly List<JournalLine> _lines;

    private JournalEntry(Guid id, string description, Currency currency, DateTimeOffset postedAt, Guid? reversalOfEntryId, IEnumerable<PostingLine> lines)
        : this(id, description, currency, postedAt, reversalOfEntryId) =>
        _lines.AddRange(lines.Select((line, index) => new JournalLine(id, index + 1, line.AccountId, line.Direction, line.Amount)));

    // Used by persistence when materializing a stored entry; the lines are loaded into _lines afterwards.
    // Stored entries were validated when they were created, so no invariant checks run here.
    private JournalEntry(Guid id, string description, Currency currency, DateTimeOffset postedAt, Guid? reversalOfEntryId)
    {
        Id = id;
        Description = description;
        Currency = currency;
        PostedAt = postedAt;
        ReversalOfEntryId = reversalOfEntryId;
        _lines = [];
    }

    public Guid Id { get; }

    public string Description { get; }

    public Currency Currency { get; }

    public DateTimeOffset PostedAt { get; }

    /// <summary>Set when this entry reverses another one.</summary>
    public Guid? ReversalOfEntryId { get; }

    // AsReadOnly: callers cannot cast the result back to List<T> and mutate the entry.
    public IReadOnlyList<JournalLine> Lines => _lines.AsReadOnly();

    /// <summary>Sum of the debit lines; equal to the sum of the credit lines by construction.</summary>
    public long TotalAmount => _lines.Where(l => l.Direction == EntryDirection.Debit).Sum(l => l.Amount);

    public static JournalEntry Create(string description, Currency currency, IReadOnlyCollection<PostingLine> lines, DateTimeOffset postedAt) =>
        CreateCore(description, currency, lines, postedAt, reversalOfEntryId: null);

    /// <summary>
    /// Creates the entry that exactly cancels this one: same accounts and amounts, opposite directions.
    /// A reversal itself cannot be reversed; to redo a reversed entry, post a new entry.
    /// </summary>
    /// <remarks>
    /// That an entry is reversed at most once cannot be known from the entry alone; it is enforced by a
    /// unique index on <see cref="ReversalOfEntryId"/> in the database.
    /// </remarks>
    public JournalEntry CreateReversal(DateTimeOffset postedAt, string? description = null)
    {
        if (ReversalOfEntryId is not null)
        {
            throw new DomainException(DomainErrors.CannotReverseReversal, $"Entry {Id} is itself a reversal and cannot be reversed.");
        }

        var reversedLines = _lines
            .Select(l => new PostingLine(l.AccountId, l.Direction.Opposite(), l.Amount))
            .ToList();

        var reversalDescription = description ?? $"Reversal of {Id}";
        if (reversalDescription.Length > MaxDescriptionLength)
        {
            reversalDescription = reversalDescription[..MaxDescriptionLength];
        }

        return CreateCore(reversalDescription, Currency, reversedLines, postedAt, reversalOfEntryId: Id);
    }

    /// <summary>
    /// Applies every line to its account's cached balance. All lines are validated first (currency,
    /// negative-balance rule, overflow) and only then are balances changed, so a rejected entry leaves
    /// every account untouched.
    /// </summary>
    /// <param name="accounts">The accounts referenced by this entry (extra accounts are ignored).</param>
    public void ApplyTo(IReadOnlyCollection<Account> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var byId = accounts.ToDictionary(a => a.Id);

        var newBalances = new List<(Account Account, long Balance)>(_lines.Count);
        foreach (var line in _lines)
        {
            if (!byId.TryGetValue(line.AccountId, out var account))
            {
                throw new DomainException(DomainErrors.AccountNotInEntry, $"Account {line.AccountId} referenced by line {line.LineNumber} was not supplied.");
            }

            newBalances.Add((account, account.BalanceAfter(line.Direction, line.Amount, Currency)));
        }

        foreach (var (account, balance) in newBalances)
        {
            account.SetBalance(balance);
        }
    }

    private static JournalEntry CreateCore(string description, Currency currency, IReadOnlyCollection<PostingLine> lines, DateTimeOffset postedAt, Guid? reversalOfEntryId)
    {
        ArgumentNullException.ThrowIfNull(currency);
        ArgumentNullException.ThrowIfNull(lines);

        description = description?.Trim() ?? string.Empty;
        if (description.Length is 0 or > MaxDescriptionLength)
        {
            throw new DomainException(DomainErrors.InvalidDescription, $"Description must be 1-{MaxDescriptionLength} characters.");
        }

        if (lines.Count < MinLines)
        {
            throw new DomainException(DomainErrors.TooFewLines, $"An entry needs at least {MinLines} lines, but had {lines.Count}.");
        }

        if (lines.Count > MaxLines)
        {
            throw new DomainException(DomainErrors.TooManyLines, $"An entry can have at most {MaxLines} lines, but had {lines.Count}.");
        }

        long debits = 0, credits = 0;
        var accountIds = new HashSet<Guid>();
        foreach (var line in lines)
        {
            Money.EnsureValidAmount(line.Amount);

            if (!accountIds.Add(line.AccountId))
            {
                // One line per account keeps balance updates and statements unambiguous; net the amounts instead.
                throw new DomainException(DomainErrors.DuplicateAccountInEntry, $"Account {line.AccountId} appears more than once in the entry.");
            }

            // Each amount is <= 2^53 and there are at most 100 lines, so these sums cannot overflow a long;
            // `checked` documents (and guards) that assumption.
            switch (line.Direction)
            {
                case EntryDirection.Debit:
                    debits = checked(debits + line.Amount);
                    break;
                case EntryDirection.Credit:
                    credits = checked(credits + line.Amount);
                    break;
                default:
                    throw new DomainException(DomainErrors.InvalidDirection, $"Unknown direction '{line.Direction}'.");
            }
        }

        if (debits != credits)
        {
            throw new DomainException(DomainErrors.UnbalancedEntry, $"Total debits ({debits}) must equal total credits ({credits}).");
        }

        return new JournalEntry(Guid.CreateVersion7(postedAt), description, currency, postedAt.ToUniversalTime(), reversalOfEntryId, lines);
    }
}
