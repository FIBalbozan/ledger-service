namespace Ledger.Domain;

/// <summary>
/// Thrown when an operation would violate a domain invariant.
/// <see cref="Code"/> is a stable, machine-readable identifier (see <see cref="DomainErrors"/>)
/// that the API maps to a ProblemDetails response; the message is for humans.
/// </summary>
public sealed class DomainException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Stable error codes for every invariant the domain enforces.</summary>
public static class DomainErrors
{
    public const string InvalidCurrency = "invalid_currency";
    public const string InvalidAmount = "invalid_amount";
    public const string InvalidAccountCode = "invalid_account_code";
    public const string InvalidAccountName = "invalid_account_name";
    public const string InvalidAccountType = "invalid_account_type";
    public const string InvalidDirection = "invalid_direction";
    public const string InvalidDescription = "invalid_description";
    public const string TooFewLines = "too_few_lines";
    public const string TooManyLines = "too_many_lines";
    public const string DuplicateAccountInEntry = "duplicate_account_in_entry";
    public const string UnbalancedEntry = "unbalanced_entry";
    public const string CurrencyMismatch = "currency_mismatch";
    public const string AccountNotInEntry = "account_not_in_entry";
    public const string InsufficientFunds = "insufficient_funds";
    public const string BalanceOverflow = "balance_overflow";
    public const string CannotReverseReversal = "cannot_reverse_reversal";
}
