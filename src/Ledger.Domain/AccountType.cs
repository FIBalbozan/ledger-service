namespace Ledger.Domain;

/// <summary>The five classic account types of double-entry bookkeeping.</summary>
public enum AccountType
{
    Asset = 1,
    Liability = 2,
    Equity = 3,
    Revenue = 4,
    Expense = 5,
}

/// <summary>Which side of an account a journal line is posted to.</summary>
public enum EntryDirection
{
    Debit = 1,
    Credit = 2,
}

public static class AccountTypeExtensions
{
    /// <summary>
    /// The side on which the account type's balance normally increases.
    /// Follows the accounting equation Assets + Expenses = Liabilities + Equity + Revenue:
    /// left-hand types are debit-normal, right-hand types are credit-normal.
    /// </summary>
    public static EntryDirection NormalSide(this AccountType type) => type switch
    {
        AccountType.Asset or AccountType.Expense => EntryDirection.Debit,
        AccountType.Liability or AccountType.Equity or AccountType.Revenue => EntryDirection.Credit,
        _ => throw new DomainException(DomainErrors.InvalidAccountType, $"Unknown account type '{type}'."),
    };

    public static EntryDirection Opposite(this EntryDirection direction) => direction switch
    {
        EntryDirection.Debit => EntryDirection.Credit,
        EntryDirection.Credit => EntryDirection.Debit,
        _ => throw new DomainException(DomainErrors.InvalidDirection, $"Unknown direction '{direction}'."),
    };
}
