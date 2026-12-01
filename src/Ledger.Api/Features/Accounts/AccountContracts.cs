using Ledger.Domain;

namespace Ledger.Api.Features.Accounts;

/// <summary>Request body of <c>POST /accounts</c>.</summary>
/// <param name="Code">Unique code: 1-32 characters of A-Z, 0-9, '-', '_' or '.'.</param>
/// <param name="Name">Display name.</param>
/// <param name="Type">Asset, Liability, Equity, Revenue or Expense.</param>
/// <param name="Currency">ISO 4217 code, e.g. EUR.</param>
/// <param name="AllowNegativeBalance">Whether the balance may go below zero. Defaults to false.</param>
public sealed record CreateAccountRequest(
    string Code,
    string Name,
    AccountType Type,
    string Currency,
    bool AllowNegativeBalance = false);

public sealed record AccountResponse(
    Guid Id,
    string Code,
    string Name,
    AccountType Type,
    string Currency,
    EntryDirection NormalSide,
    bool AllowNegativeBalance,
    long Balance,
    DateTimeOffset CreatedAt)
{
    public static AccountResponse From(Account account) => new(
        account.Id,
        account.Code,
        account.Name,
        account.Type,
        account.Currency.Code,
        account.NormalSide,
        account.AllowNegativeBalance,
        account.Balance,
        account.CreatedAt);
}

/// <summary>Response of <c>GET /accounts/{id}/balance</c>.</summary>
/// <param name="AccountId">The account.</param>
/// <param name="Currency">ISO 4217 code of the account.</param>
/// <param name="NormalSide">Side on which the balance increases (Debit for assets/expenses, Credit otherwise).</param>
/// <param name="Balance">In minor units, positive on the account's normal side.</param>
/// <param name="CurrencyMinorUnits">Decimal places of the currency, so clients can format the amount (EUR: 2, JPY: 0).</param>
public sealed record AccountBalanceResponse(
    Guid AccountId,
    string Currency,
    int CurrencyMinorUnits,
    EntryDirection NormalSide,
    long Balance);
