using System.Net;
using Ledger.Api.Features.Transactions;
using Ledger.Domain;
using Ledger.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ledger.IntegrationTests.Transactions;

public class TransactionsApiTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    [Fact]
    public async Task A_multi_line_entry_is_posted_and_updates_every_balance()
    {
        var cash = await Api.CreateAccountAsync(AccountType.Asset);
        var sales = await Api.CreateAccountAsync(AccountType.Revenue);
        var vat = await Api.CreateAccountAsync(AccountType.Liability);

        // A sale of 100.00 + 21.00 VAT, paid in cash.
        var response = await Api.PostTransactionAsync(
            "EUR",
            new PostingLineRequest(cash.Id, EntryDirection.Debit, 12_100),
            new PostingLineRequest(sales.Id, EntryDirection.Credit, 10_000),
            new PostingLineRequest(vat.Id, EntryDirection.Credit, 2_100));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var transaction = await LedgerApi.ReadAsync<TransactionResponse>(response);
        response.Headers.Location.ShouldBe(new Uri($"/transactions/{transaction.Id}", UriKind.Relative));
        transaction.TotalAmount.ShouldBe(12_100);
        transaction.Lines.Count.ShouldBe(3);
        (await Api.BalanceAsync(cash.Id)).ShouldBe(12_100);
        (await Api.BalanceAsync(sales.Id)).ShouldBe(10_000);
        (await Api.BalanceAsync(vat.Id)).ShouldBe(2_100);
    }

    [Fact]
    public async Task A_posted_transaction_can_be_read_back()
    {
        var wallet = await Api.CreateFundedAccountAsync(5_000);
        var other = await Api.CreateAccountAsync();
        var posted = await Api.TransferOkAsync(wallet.Id, other.Id, 1_234);

        var response = await Client.GetAsync($"/transactions/{posted.Id}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LedgerApi.ReadAsync<TransactionResponse>(response)).ShouldBeEquivalentTo(posted);
    }

    [Fact]
    public async Task An_unknown_transaction_returns_404() =>
        (await ProblemResponse.ReadAsync(await Client.GetAsync($"/transactions/{Guid.CreateVersion7()}", Ct)))
            .ErrorCode.ShouldBe("transaction_not_found");

    [Fact]
    public async Task A_transfer_moves_money_between_accounts()
    {
        var from = await Api.CreateFundedAccountAsync(10_000);
        var to = await Api.CreateAccountAsync();

        var transfer = await Api.TransferOkAsync(from.Id, to.Id, 2_500);

        transfer.Description.ShouldBe("Transfer");
        transfer.Lines.ShouldBe(
        [
            new TransactionLineResponse(1, to.Id, EntryDirection.Debit, 2_500),
            new TransactionLineResponse(2, from.Id, EntryDirection.Credit, 2_500),
        ]);
        (await Api.BalanceAsync(from.Id)).ShouldBe(7_500);
        (await Api.BalanceAsync(to.Id)).ShouldBe(2_500);
    }

    [Fact]
    public async Task An_unbalanced_entry_is_rejected_with_422()
    {
        var a = await Api.CreateAccountAsync(allowNegative: true);
        var b = await Api.CreateAccountAsync(allowNegative: true);

        var response = await Api.PostTransactionAsync(
            "EUR",
            new PostingLineRequest(a.Id, EntryDirection.Debit, 100),
            new PostingLineRequest(b.Id, EntryDirection.Credit, 99));

        await ShouldBeRejected(response, HttpStatusCode.UnprocessableEntity, "unbalanced_entry");
    }

    [Fact]
    public async Task Insufficient_funds_are_rejected_and_nothing_is_written()
    {
        var from = await Api.CreateFundedAccountAsync(1_000);
        var to = await Api.CreateAccountAsync();

        await ShouldBeRejected(await Api.TransferAsync(from.Id, to.Id, 1_001), HttpStatusCode.UnprocessableEntity, "insufficient_funds");

        (await Api.BalanceAsync(from.Id)).ShouldBe(1_000);
        (await Api.BalanceAsync(to.Id)).ShouldBe(0);
        await using var scope = CreateDbScope();
        (await scope.Db.JournalEntries.CountAsync(Ct)).ShouldBe(1); // only the funding entry
    }

    [Fact]
    public async Task Unknown_accounts_are_rejected_with_422()
    {
        var from = await Api.CreateFundedAccountAsync(1_000);

        await ShouldBeRejected(await Api.TransferAsync(from.Id, Guid.CreateVersion7(), 10), HttpStatusCode.UnprocessableEntity, "unknown_account");
    }

    [Fact]
    public async Task A_currency_that_does_not_match_the_accounts_is_rejected()
    {
        var from = await Api.CreateFundedAccountAsync(1_000);
        var to = await Api.CreateAccountAsync();

        await ShouldBeRejected(await Api.TransferAsync(from.Id, to.Id, 10, currency: "USD"), HttpStatusCode.UnprocessableEntity, "currency_mismatch");
    }

    [Fact]
    public async Task A_transfer_to_the_same_account_is_rejected()
    {
        var account = await Api.CreateFundedAccountAsync(1_000);

        await ShouldBeRejected(await Api.TransferAsync(account.Id, account.Id, 10), HttpStatusCode.UnprocessableEntity, "duplicate_account_in_entry");
    }

    [Fact]
    public async Task Reversing_a_transaction_restores_the_balances()
    {
        var from = await Api.CreateFundedAccountAsync(5_000);
        var to = await Api.CreateAccountAsync();
        var transfer = await Api.TransferOkAsync(from.Id, to.Id, 1_200);

        var response = await Api.ReverseAsync(transfer.Id, "Customer refund");

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var reversal = await LedgerApi.ReadAsync<TransactionResponse>(response);
        reversal.ReversalOfTransactionId.ShouldBe(transfer.Id);
        reversal.Description.ShouldBe("Customer refund");
        (await Api.BalanceAsync(from.Id)).ShouldBe(5_000);
        (await Api.BalanceAsync(to.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task A_reversal_without_a_body_gets_a_default_description()
    {
        var from = await Api.CreateFundedAccountAsync(5_000);
        var to = await Api.CreateAccountAsync();
        var transfer = await Api.TransferOkAsync(from.Id, to.Id, 100);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/transactions/{transfer.Id}/reverse");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await Client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await LedgerApi.ReadAsync<TransactionResponse>(response)).Description.ShouldBe($"Reversal of {transfer.Id}");
    }

    [Fact]
    public async Task A_transaction_can_only_be_reversed_once()
    {
        var from = await Api.CreateFundedAccountAsync(5_000);
        var to = await Api.CreateAccountAsync(allowNegative: true);
        var transfer = await Api.TransferOkAsync(from.Id, to.Id, 100);
        (await Api.ReverseAsync(transfer.Id)).StatusCode.ShouldBe(HttpStatusCode.Created);

        await ShouldBeRejected(await Api.ReverseAsync(transfer.Id), HttpStatusCode.Conflict, "transaction_already_reversed");
    }

    [Fact]
    public async Task A_reversal_cannot_itself_be_reversed()
    {
        var from = await Api.CreateFundedAccountAsync(5_000);
        var to = await Api.CreateAccountAsync();
        var transfer = await Api.TransferOkAsync(from.Id, to.Id, 100);
        var reversal = await LedgerApi.ReadAsync<TransactionResponse>(await Api.ReverseAsync(transfer.Id));

        await ShouldBeRejected(await Api.ReverseAsync(reversal.Id), HttpStatusCode.UnprocessableEntity, "cannot_reverse_reversal");
    }

    [Fact]
    public async Task Reversing_an_unknown_transaction_returns_404() =>
        await ShouldBeRejected(await Api.ReverseAsync(Guid.CreateVersion7()), HttpStatusCode.NotFound, "transaction_not_found");

    [Fact]
    public async Task A_reversal_that_would_overdraw_an_account_is_rejected()
    {
        var funding = await Api.CreateAccountAsync(AccountType.Equity);
        var wallet = await Api.CreateAccountAsync();
        var other = await Api.CreateAccountAsync();
        var deposit = await Api.TransferOkAsync(funding.Id, wallet.Id, 1_000);
        await Api.TransferOkAsync(wallet.Id, other.Id, 800);

        await ShouldBeRejected(await Api.ReverseAsync(deposit.Id), HttpStatusCode.UnprocessableEntity, "insufficient_funds");
        (await Api.BalanceAsync(wallet.Id)).ShouldBe(200);
    }

    private static async Task ShouldBeRejected(HttpResponseMessage response, HttpStatusCode status, string errorCode)
    {
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        (await ProblemResponse.ReadAsync(response)).ErrorCode.ShouldBe(errorCode);
    }
}
