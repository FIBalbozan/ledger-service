using System.Net;
using Ledger.Api.Features.Accounts;
using Ledger.Domain;
using Ledger.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ledger.IntegrationTests.Accounts;

public class StatementAndReconciliationTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    [Fact]
    public async Task A_statement_pages_through_postings_newest_first_without_gaps_or_duplicates()
    {
        var wallet = await Api.CreateFundedAccountAsync(100_000);
        var other = await Api.CreateAccountAsync();
        for (var amount = 1; amount <= 11; amount++)
        {
            await Api.TransferOkAsync(wallet.Id, other.Id, amount);
        }

        var seen = new List<StatementLineResponse>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var url = $"/accounts/{wallet.Id}/entries?limit=5" + (cursor is null ? "" : $"&cursor={cursor}");
            var page = (await Client.GetFromJsonAsync<AccountStatementResponse>(url, LedgerApi.Json, Ct))!;
            seen.AddRange(page.Items);
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null);

        pages.ShouldBe(3); // 12 postings (1 funding + 11 transfers) in pages of 5, 5, 2
        seen.Select(l => l.Amount).ShouldBe([11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 100_000]);
        seen.Take(11).ShouldAllBe(l => l.Direction == EntryDirection.Credit && l.BalanceEffect == -l.Amount);
        seen[^1].BalanceEffect.ShouldBe(100_000);
        seen.Select(l => l.TransactionId).Distinct().Count().ShouldBe(12);
        seen.Sum(l => l.BalanceEffect).ShouldBe(await Api.BalanceAsync(wallet.Id));
    }

    [Fact]
    public async Task An_account_without_postings_has_an_empty_statement()
    {
        var account = await Api.CreateAccountAsync();

        var page = (await Client.GetFromJsonAsync<AccountStatementResponse>($"/accounts/{account.Id}/entries", LedgerApi.Json, Ct))!;

        page.Items.ShouldBeEmpty();
        page.NextCursor.ShouldBeNull();
    }

    [Theory]
    [InlineData("limit=0", "invalid_page_size")]
    [InlineData("limit=201", "invalid_page_size")]
    [InlineData("cursor=not-a-cursor", "invalid_cursor")]
    [InlineData("cursor=LTE", "invalid_cursor")] // base64url of "-1"
    public async Task Invalid_paging_parameters_return_400(string query, string errorCode)
    {
        var account = await Api.CreateAccountAsync();

        var response = await Client.GetAsync($"/accounts/{account.Id}/entries?{query}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemResponse.ReadAsync(response)).ErrorCode.ShouldBe(errorCode);
    }

    [Fact]
    public async Task The_statement_of_an_unknown_account_returns_404() =>
        (await Client.GetAsync($"/accounts/{Guid.CreateVersion7()}/entries", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

    [Fact]
    public async Task Reconciliation_is_clean_after_normal_activity()
    {
        var eurWallet = await Api.CreateFundedAccountAsync(10_000);
        var eurOther = await Api.CreateAccountAsync();
        var transfer = await Api.TransferOkAsync(eurWallet.Id, eurOther.Id, 2_500);
        await Api.ReverseAsync(transfer.Id);
        await Api.CreateFundedAccountAsync(500, currency: "JPY");

        var report = await Api.ReconcileAsync();

        report.IsConsistent.ShouldBeTrue();
        report.Mismatches.ShouldBeEmpty();
        report.AccountsChecked.ShouldBe(5);
        report.TrialBalances.Select(t => (t.Currency, t.TotalDebits, t.TotalCredits)).ShouldBe(
            [("EUR", 15_000L, 15_000L), ("JPY", 500L, 500L)]);
    }

    [Fact]
    public async Task Reconciliation_reports_a_cached_balance_that_drifted_from_its_postings()
    {
        var wallet = await Api.CreateFundedAccountAsync(10_000);

        // Simulate a bug that changed a balance without a posting.
        await using (var scope = CreateDbScope())
        {
            await scope.Db.Database.ExecuteSqlAsync($"UPDATE Accounts SET Balance = Balance + 1 WHERE Id = {wallet.Id}", Ct);
        }

        var report = await Api.ReconcileAsync();

        report.IsConsistent.ShouldBeFalse();
        var mismatch = report.Mismatches.ShouldHaveSingleItem();
        mismatch.AccountId.ShouldBe(wallet.Id);
        mismatch.CachedBalance.ShouldBe(10_001);
        mismatch.ComputedBalance.ShouldBe(10_000);
    }
}
