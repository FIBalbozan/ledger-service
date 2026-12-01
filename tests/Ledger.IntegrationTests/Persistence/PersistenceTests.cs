using Ledger.Api.Persistence;
using Ledger.Domain;
using Ledger.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ledger.IntegrationTests.Persistence;

/// <summary>Checks that the EF Core mapping round-trips the domain model and enforces the database-level rules.</summary>
public class PersistenceTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static Account NewAccount(string code, AccountType type = AccountType.Asset, bool allowNegative = false) =>
        Account.Open(code, $"Account {code}", type, Currency.FromCode("EUR"), allowNegative, Now);

    [Fact]
    public async Task The_model_has_no_changes_missing_from_the_migrations()
    {
        await using var scope = CreateDbScope();

        scope.Db.Database.HasPendingModelChanges().ShouldBeFalse("run 'dotnet ef migrations add' after changing the model");
    }

    [Fact]
    public async Task Accounts_round_trip()
    {
        var account = NewAccount("RT-1", AccountType.Liability, allowNegative: true);
        await using (var scope = CreateDbScope())
        {
            scope.Db.Accounts.Add(account);
            await scope.Db.SaveChangesAsync(Ct);
        }

        await using (var scope = CreateDbScope())
        {
            var loaded = await scope.Db.Accounts.SingleAsync(a => a.Id == account.Id, Ct);

            loaded.ShouldBeEquivalentTo(account);
        }
    }

    [Fact]
    public async Task Journal_entries_round_trip_with_their_lines_in_order()
    {
        var (funding, wallet) = (NewAccount("FUND", AccountType.Equity, allowNegative: true), NewAccount("WALLET"));
        var entry = JournalEntry.Create("Initial funding", Currency.FromCode("EUR"), [PostingLine.Debit(wallet.Id, 1_000), PostingLine.Credit(funding.Id, 1_000)], Now);
        entry.ApplyTo([funding, wallet]);

        await using (var scope = CreateDbScope())
        {
            scope.Db.AddRange(funding, wallet, entry);
            await scope.Db.SaveChangesAsync(Ct);
        }

        await using (var scope = CreateDbScope())
        {
            var loaded = await scope.Db.JournalEntries.Include(e => e.Lines).SingleAsync(e => e.Id == entry.Id, Ct);
            loaded.Description.ShouldBe("Initial funding");
            loaded.Currency.Code.ShouldBe("EUR");
            loaded.PostedAt.ShouldBe(Now);
            loaded.Lines.OrderBy(l => l.LineNumber).Select(l => (l.AccountId, l.Direction, l.Amount)).ShouldBe(
                [(wallet.Id, EntryDirection.Debit, 1_000L), (funding.Id, EntryDirection.Credit, 1_000L)]);

            (await scope.Db.Accounts.SingleAsync(a => a.Id == wallet.Id, Ct)).Balance.ShouldBe(1_000);
            // Equity is credit-normal: crediting it increases its balance (an owner contributing capital).
            (await scope.Db.Accounts.SingleAsync(a => a.Id == funding.Id, Ct)).Balance.ShouldBe(1_000);
        }
    }

    [Fact]
    public async Task A_stale_account_update_fails_with_a_concurrency_exception()
    {
        // Two units of work read the same account, both post to it; the second save must not silently
        // overwrite the first balance (a lost update). This is the foundation of the phase-3 retry logic.
        var funding = NewAccount("FUND", AccountType.Equity, allowNegative: true);
        var wallet = NewAccount("WALLET");
        await using (var scope = CreateDbScope())
        {
            scope.Db.AddRange(funding, wallet);
            await scope.Db.SaveChangesAsync(Ct);
        }

        await using var first = CreateDbScope();
        await using var second = CreateDbScope();
        var firstAccounts = await first.Db.Accounts.ToListAsync(Ct);
        var secondAccounts = await second.Db.Accounts.ToListAsync(Ct);

        Deposit(firstAccounts, 100).ApplyTo(firstAccounts);
        await first.Db.SaveChangesAsync(Ct);

        Deposit(secondAccounts, 200).ApplyTo(secondAccounts);
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => second.Db.SaveChangesAsync(Ct));

        await using var verify = CreateDbScope();
        (await verify.Db.Accounts.SingleAsync(a => a.Id == wallet.Id, Ct)).Balance.ShouldBe(100);

        JournalEntry Deposit(List<Account> accounts, long amount) => JournalEntry.Create(
            "Deposit",
            Currency.FromCode("EUR"),
            [PostingLine.Debit(accounts.Single(a => a.Code == "WALLET").Id, amount), PostingLine.Credit(accounts.Single(a => a.Code == "FUND").Id, amount)],
            Now);
    }

    [Fact]
    public async Task An_entry_cannot_be_reversed_twice()
    {
        var (a, b) = (NewAccount("A", allowNegative: true), NewAccount("B", allowNegative: true));
        var entry = JournalEntry.Create("Original", Currency.FromCode("EUR"), [PostingLine.Debit(a.Id, 10), PostingLine.Credit(b.Id, 10)], Now);
        await using (var scope = CreateDbScope())
        {
            scope.Db.AddRange(a, b, entry, entry.CreateReversal(Now));
            await scope.Db.SaveChangesAsync(Ct);
        }

        await using (var scope = CreateDbScope())
        {
            scope.Db.Add(entry.CreateReversal(Now));

            var ex = await Should.ThrowAsync<DbUpdateException>(() => scope.Db.SaveChangesAsync(Ct));
            ex.IsUniqueViolation("IX_JournalEntries_ReversalOfEntryId").ShouldBeTrue();
        }
    }
}
