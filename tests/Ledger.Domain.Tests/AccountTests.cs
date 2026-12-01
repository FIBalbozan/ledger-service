namespace Ledger.Domain.Tests;

public class AccountTests
{
    [Fact]
    public void Open_creates_an_account_with_zero_balance()
    {
        var account = Account.Open("ASSET-CASH-EUR", "  Cash  ", AccountType.Asset, TestData.Eur, allowNegativeBalance: false, TestData.Now);

        account.Id.Version.ShouldBe(7);
        account.Code.ShouldBe("ASSET-CASH-EUR");
        account.Name.ShouldBe("Cash");
        account.Type.ShouldBe(AccountType.Asset);
        account.Currency.ShouldBe(TestData.Eur);
        account.AllowNegativeBalance.ShouldBeFalse();
        account.Balance.ShouldBe(0);
        account.CreatedAt.ShouldBe(TestData.Now);
    }

    [Fact]
    public void Created_at_is_normalised_to_utc()
    {
        var local = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(2));

        var account = Account.Open("A1", "Cash", AccountType.Asset, TestData.Eur, false, local);

        account.CreatedAt.Offset.ShouldBe(TimeSpan.Zero);
        account.CreatedAt.ShouldBe(local);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("lowercase")]
    [InlineData("HAS SPACE")]
    [InlineData("TOO-LONG-0123456789-0123456789-01")]
    [InlineData("ÇAĞ")]
    public void Invalid_codes_are_rejected(string? code) =>
        Should.Throw<DomainException>(() => Account.Open(code!, "Name", AccountType.Asset, TestData.Eur, false, TestData.Now))
            .Code.ShouldBe(DomainErrors.InvalidAccountCode);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_names_are_rejected(string? name) =>
        Should.Throw<DomainException>(() => Account.Open("A1", name!, AccountType.Asset, TestData.Eur, false, TestData.Now))
            .Code.ShouldBe(DomainErrors.InvalidAccountName);

    [Fact]
    public void Too_long_names_are_rejected() =>
        Should.Throw<DomainException>(() => Account.Open("A1", new string('x', Account.MaxNameLength + 1), AccountType.Asset, TestData.Eur, false, TestData.Now))
            .Code.ShouldBe(DomainErrors.InvalidAccountName);

    [Fact]
    public void Undefined_account_types_are_rejected() =>
        Should.Throw<DomainException>(() => Account.Open("A1", "Name", (AccountType)99, TestData.Eur, false, TestData.Now))
            .Code.ShouldBe(DomainErrors.InvalidAccountType);

    [Theory]
    [InlineData(AccountType.Asset, EntryDirection.Debit)]
    [InlineData(AccountType.Expense, EntryDirection.Debit)]
    [InlineData(AccountType.Liability, EntryDirection.Credit)]
    [InlineData(AccountType.Equity, EntryDirection.Credit)]
    [InlineData(AccountType.Revenue, EntryDirection.Credit)]
    public void Each_account_type_has_its_normal_balance_side(AccountType type, EntryDirection expected) =>
        TestData.Account(type).NormalSide.ShouldBe(expected);

    [Theory]
    [InlineData(AccountType.Asset, EntryDirection.Debit, 100)]
    [InlineData(AccountType.Asset, EntryDirection.Credit, -100)]
    [InlineData(AccountType.Expense, EntryDirection.Debit, 100)]
    [InlineData(AccountType.Expense, EntryDirection.Credit, -100)]
    [InlineData(AccountType.Liability, EntryDirection.Credit, 100)]
    [InlineData(AccountType.Liability, EntryDirection.Debit, -100)]
    [InlineData(AccountType.Equity, EntryDirection.Credit, 100)]
    [InlineData(AccountType.Equity, EntryDirection.Debit, -100)]
    [InlineData(AccountType.Revenue, EntryDirection.Credit, 100)]
    [InlineData(AccountType.Revenue, EntryDirection.Debit, -100)]
    public void Postings_increase_the_balance_on_the_normal_side_and_decrease_it_on_the_other(
        AccountType type, EntryDirection direction, long expectedEffect) =>
        TestData.Account(type).SignedEffect(direction, 100).ShouldBe(expectedEffect);
}
