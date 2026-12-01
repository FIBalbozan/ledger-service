namespace Ledger.Domain.Tests;

internal static class TestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    public static readonly Currency Eur = Currency.FromCode("EUR");

    public static readonly Currency Usd = Currency.FromCode("USD");

    private static int s_counter;

    public static Account Account(AccountType type = AccountType.Asset, bool allowNegative = false, Currency? currency = null) =>
        Domain.Account.Open(
            $"ACC-{Interlocked.Increment(ref s_counter)}",
            $"{type} account",
            type,
            currency ?? Eur,
            allowNegative,
            Now);

    /// <summary>An asset account funded from an equity account that may go negative.</summary>
    public static Account FundedAsset(long balance, Currency? currency = null)
    {
        var asset = Account(AccountType.Asset, currency: currency);
        var funding = Account(AccountType.Equity, allowNegative: true, currency: currency);
        Transfer(funding, asset, balance).ApplyTo([funding, asset]);
        return asset;
    }

    /// <summary>A two-line entry debiting <paramref name="to"/> and crediting <paramref name="from"/>.</summary>
    public static JournalEntry Transfer(Account from, Account to, long amount, string description = "Test transfer") =>
        JournalEntry.Create(
            description,
            from.Currency,
            [PostingLine.Debit(to.Id, amount), PostingLine.Credit(from.Id, amount)],
            Now);
}
