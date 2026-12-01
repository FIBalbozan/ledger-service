using System.Text.RegularExpressions;

namespace Ledger.Domain;

/// <summary>
/// A ledger account. Its <see cref="Balance"/> is a cached projection of all journal lines posted to it,
/// kept in the account's <em>normal-balance convention</em>: a positive balance means the account is on
/// its normal side (an asset holds money, a liability is owed), a negative balance means it is on the
/// opposite side.
/// </summary>
/// <remarks>
/// The balance can only change through <see cref="JournalEntry.ApplyTo"/>, so it never drifts from the
/// postings except through a bug, which the reconciliation check is there to catch.
/// </remarks>
public sealed partial class Account
{
    public const int MaxCodeLength = 32;
    public const int MaxNameLength = 200;

    private Account(Guid id, string code, string name, AccountType type, Currency currency, bool allowNegativeBalance, DateTimeOffset createdAt)
    {
        Id = id;
        Code = code;
        Name = name;
        Type = type;
        Currency = currency;
        AllowNegativeBalance = allowNegativeBalance;
        CreatedAt = createdAt;
    }

    public Guid Id { get; }

    /// <summary>Human-friendly unique code, e.g. <c>ASSET-CASH-EUR</c> or <c>1000</c>.</summary>
    public string Code { get; }

    public string Name { get; }

    public AccountType Type { get; }

    public Currency Currency { get; }

    /// <summary>
    /// Whether the balance may go below zero (i.e. to the account's non-normal side). Typically false for
    /// customer wallets, true for clearing/funding accounts that represent the outside world.
    /// </summary>
    public bool AllowNegativeBalance { get; }

    /// <summary>Balance in minor units, in the normal-balance convention (see the class remarks).</summary>
    public long Balance { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public EntryDirection NormalSide => Type.NormalSide();

    public static Account Open(
        string code,
        string name,
        AccountType type,
        Currency currency,
        bool allowNegativeBalance,
        DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(currency);

        code = code?.Trim() ?? string.Empty;
        if (!CodePattern().IsMatch(code))
        {
            throw new DomainException(
                DomainErrors.InvalidAccountCode,
                $"Account code must be 1-{MaxCodeLength} characters of A-Z, 0-9, '-', '_' or '.'.");
        }

        name = name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaxNameLength)
        {
            throw new DomainException(DomainErrors.InvalidAccountName, $"Account name must be 1-{MaxNameLength} characters.");
        }

        if (!Enum.IsDefined(type))
        {
            throw new DomainException(DomainErrors.InvalidAccountType, $"Unknown account type '{type}'.");
        }

        return new Account(Guid.CreateVersion7(createdAt), code, name, type, currency, allowNegativeBalance, createdAt.ToUniversalTime());
    }

    /// <summary>
    /// Effect of posting <paramref name="amount"/> on <paramref name="direction"/>: positive on the normal
    /// side, negative on the opposite side.
    /// </summary>
    public long SignedEffect(EntryDirection direction, long amount) =>
        direction == NormalSide ? amount : -amount;

    /// <summary>
    /// Computes the balance after a posting without changing state, throwing if the posting is not allowed.
    /// Used to validate every line of an entry before any account is mutated.
    /// </summary>
    internal long BalanceAfter(EntryDirection direction, long amount, Currency currency)
    {
        if (currency != Currency)
        {
            throw new DomainException(
                DomainErrors.CurrencyMismatch,
                $"Account {Code} is denominated in {Currency} but the entry is in {currency}.");
        }

        long newBalance;
        try
        {
            newBalance = checked(Balance + SignedEffect(direction, amount));
        }
        catch (OverflowException)
        {
            throw new DomainException(DomainErrors.BalanceOverflow, $"Posting to account {Code} would overflow its balance.");
        }

        if (newBalance < 0 && !AllowNegativeBalance)
        {
            throw new DomainException(
                DomainErrors.InsufficientFunds,
                $"Account {Code} does not allow a negative balance (balance {Balance}, posting {direction} {amount}).");
        }

        return newBalance;
    }

    internal void SetBalance(long newBalance) => Balance = newBalance;

    [GeneratedRegex(@"^[A-Z0-9._-]{1,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
