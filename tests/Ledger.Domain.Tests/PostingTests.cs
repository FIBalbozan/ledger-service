namespace Ledger.Domain.Tests;

/// <summary>Tests for applying journal entries to account balances (<see cref="JournalEntry.ApplyTo"/>).</summary>
public class PostingTests
{
    [Fact]
    public void A_transfer_moves_money_between_asset_accounts()
    {
        var from = TestData.FundedAsset(10_000);
        var to = TestData.Account(AccountType.Asset);

        TestData.Transfer(from, to, 2_500).ApplyTo([from, to]);

        from.Balance.ShouldBe(7_500);
        to.Balance.ShouldBe(2_500);
    }

    [Fact]
    public void Revenue_increases_with_credits_while_cash_increases_with_debits()
    {
        var cash = TestData.Account(AccountType.Asset);
        var sales = TestData.Account(AccountType.Revenue);

        // A sale: debit cash, credit revenue. Both balances grow in their own normal convention.
        TestData.Transfer(sales, cash, 4_200).ApplyTo([sales, cash]);

        cash.Balance.ShouldBe(4_200);
        sales.Balance.ShouldBe(4_200);
    }

    [Fact]
    public void An_entry_that_would_make_a_non_negative_account_negative_is_rejected_and_changes_nothing()
    {
        var from = TestData.FundedAsset(1_000);
        var to = TestData.Account(AccountType.Asset);

        // The failing line comes second, so a naive implementation would already have changed "to".
        var entry = JournalEntry.Create(
            "Overdraw",
            TestData.Eur,
            [PostingLine.Debit(to.Id, 1_001), PostingLine.Credit(from.Id, 1_001)],
            TestData.Now);

        Should.Throw<DomainException>(() => entry.ApplyTo([from, to])).Code.ShouldBe(DomainErrors.InsufficientFunds);
        from.Balance.ShouldBe(1_000);
        to.Balance.ShouldBe(0);
    }

    [Fact]
    public void Spending_the_exact_balance_leaves_zero()
    {
        var from = TestData.FundedAsset(1_000);
        var to = TestData.Account(AccountType.Asset);

        TestData.Transfer(from, to, 1_000).ApplyTo([from, to]);

        from.Balance.ShouldBe(0);
    }

    [Fact]
    public void Accounts_that_allow_a_negative_balance_can_go_below_zero()
    {
        var clearing = TestData.Account(AccountType.Asset, allowNegative: true);
        var wallet = TestData.Account(AccountType.Asset);

        TestData.Transfer(clearing, wallet, 500).ApplyTo([clearing, wallet]);

        clearing.Balance.ShouldBe(-500);
        wallet.Balance.ShouldBe(500);
    }

    [Fact]
    public void Accounts_in_a_different_currency_than_the_entry_are_rejected()
    {
        var eur = TestData.Account(AccountType.Asset, allowNegative: true);
        var usd = TestData.Account(AccountType.Asset, currency: TestData.Usd);
        var entry = JournalEntry.Create(
            "Cross-currency",
            TestData.Eur,
            [PostingLine.Debit(usd.Id, 100), PostingLine.Credit(eur.Id, 100)],
            TestData.Now);

        Should.Throw<DomainException>(() => entry.ApplyTo([eur, usd])).Code.ShouldBe(DomainErrors.CurrencyMismatch);
        eur.Balance.ShouldBe(0);
        usd.Balance.ShouldBe(0);
    }

    [Fact]
    public void All_referenced_accounts_must_be_supplied()
    {
        var from = TestData.FundedAsset(1_000);
        var to = TestData.Account(AccountType.Asset);

        Should.Throw<DomainException>(() => TestData.Transfer(from, to, 100).ApplyTo([from]))
            .Code.ShouldBe(DomainErrors.AccountNotInEntry);
        from.Balance.ShouldBe(1_000);
    }

    [Fact]
    public void A_posting_that_would_overflow_a_balance_is_rejected()
    {
        var source = TestData.Account(AccountType.Equity, allowNegative: true);
        var target = TestData.Account(AccountType.Asset);

        // long.MaxValue / MaxAmount is ~1024, so roughly the 1025th maximum-size posting overflows.
        DomainException? failure = null;
        for (var i = 0; i < 1_100 && failure is null; i++)
        {
            var before = target.Balance;
            try
            {
                TestData.Transfer(source, target, Money.MaxAmount).ApplyTo([source, target]);
            }
            catch (DomainException ex)
            {
                failure = ex;
                target.Balance.ShouldBe(before);
            }
        }

        failure.ShouldNotBeNull().Code.ShouldBe(DomainErrors.BalanceOverflow);
        target.Balance.ShouldBePositive();
    }

    [Fact]
    public void Applying_an_entry_and_its_reversal_restores_every_balance()
    {
        var from = TestData.FundedAsset(5_000);
        var to = TestData.Account(AccountType.Asset);
        var entry = TestData.Transfer(from, to, 1_200);

        entry.ApplyTo([from, to]);
        entry.CreateReversal(TestData.Now).ApplyTo([from, to]);

        from.Balance.ShouldBe(5_000);
        to.Balance.ShouldBe(0);
    }

    [Fact]
    public void A_reversal_is_rejected_when_the_money_has_already_been_spent()
    {
        var funding = TestData.Account(AccountType.Equity, allowNegative: true);
        var wallet = TestData.Account(AccountType.Asset);
        var other = TestData.Account(AccountType.Asset);
        var deposit = TestData.Transfer(funding, wallet, 1_000);
        deposit.ApplyTo([funding, wallet]);
        TestData.Transfer(wallet, other, 800).ApplyTo([wallet, other]);

        Should.Throw<DomainException>(() => deposit.CreateReversal(TestData.Now).ApplyTo([funding, wallet]))
            .Code.ShouldBe(DomainErrors.InsufficientFunds);
        wallet.Balance.ShouldBe(200);
    }

    [Fact]
    public void The_accounting_equation_holds_after_many_random_entries()
    {
        // Assets + Expenses = Liabilities + Equity + Revenue, for any sequence of balanced entries.
        var accounts = Enum.GetValues<AccountType>()
            .SelectMany(type => Enumerable.Range(0, 3).Select(_ => TestData.Account(type, allowNegative: true)))
            .ToList();
        var random = new Random(20261201);

        for (var i = 0; i < 1_000; i++)
        {
            var picked = accounts.OrderBy(_ => random.Next()).Take(random.Next(2, 6)).ToList();
            var debitAmounts = picked.Skip(1).Select(_ => (long)random.Next(1, 1_000_000)).ToList();
            var lines = picked.Skip(1)
                .Zip(debitAmounts, (account, amount) => PostingLine.Debit(account.Id, amount))
                .Append(PostingLine.Credit(picked[0].Id, debitAmounts.Sum()))
                .ToList();

            JournalEntry.Create($"Random {i}", TestData.Eur, lines, TestData.Now).ApplyTo(picked);
        }

        var debitNormal = accounts.Where(a => a.NormalSide == EntryDirection.Debit).Sum(a => a.Balance);
        var creditNormal = accounts.Where(a => a.NormalSide == EntryDirection.Credit).Sum(a => a.Balance);
        debitNormal.ShouldBe(creditNormal);
        accounts.ShouldContain(a => a.Balance != 0);
    }
}
