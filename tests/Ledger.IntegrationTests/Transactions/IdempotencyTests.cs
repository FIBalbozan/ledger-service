using System.Net;
using System.Text;
using Ledger.Api.Features.Transactions;
using Ledger.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ledger.IntegrationTests.Transactions;

public class IdempotencyTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    [Fact]
    public async Task Repeating_a_request_with_the_same_key_replays_the_original_response()
    {
        var (from, to) = (await Api.CreateFundedAccountAsync(10_000), await Api.CreateAccountAsync());
        var key = Guid.NewGuid().ToString();

        var first = await Api.TransferAsync(from.Id, to.Id, 1_500, idempotencyKey: key);
        var second = await Api.TransferAsync(from.Id, to.Id, 1_500, idempotencyKey: key);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await second.Content.ReadAsStringAsync(Ct)).ShouldBe(await first.Content.ReadAsStringAsync(Ct));
        second.Headers.Location.ShouldBe(first.Headers.Location);
        first.Headers.Contains("Idempotent-Replayed").ShouldBeFalse();
        second.Headers.GetValues("Idempotent-Replayed").ShouldBe(["true"]);

        (await Api.BalanceAsync(from.Id)).ShouldBe(8_500); // moved once, not twice
        await ShouldHaveTransfers(1);
    }

    [Fact]
    public async Task The_same_request_formatted_differently_is_still_a_replay()
    {
        var (from, to) = (await Api.CreateFundedAccountAsync(10_000), await Api.CreateAccountAsync());
        var key = Guid.NewGuid().ToString();
        var compact = $$"""{"fromAccountId":"{{from.Id}}","toAccountId":"{{to.Id}}","amount":100,"currency":"EUR"}""";
        var reordered = $$"""
            {
              "currency": "EUR",
              "amount": 100,
              "toAccountId": "{{to.Id.ToString().ToUpperInvariant()}}",
              "fromAccountId": "{{from.Id}}",
              "description": null
            }
            """;

        var first = await PostRawAsync("/transfers", compact, key);
        var second = await PostRawAsync("/transfers", reordered, key);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.Headers.Contains("Idempotent-Replayed").ShouldBeTrue();
        await ShouldHaveTransfers(1);
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_request_is_rejected_with_422()
    {
        var (from, to) = (await Api.CreateFundedAccountAsync(10_000), await Api.CreateAccountAsync());
        var key = Guid.NewGuid().ToString();
        (await Api.TransferAsync(from.Id, to.Id, 100, idempotencyKey: key)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var response = await Api.TransferAsync(from.Id, to.Id, 101, idempotencyKey: key);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ProblemResponse.ReadAsync(response)).ErrorCode.ShouldBe("idempotency_key_reused");
        (await Api.BalanceAsync(from.Id)).ShouldBe(9_900);
    }

    [Fact]
    public async Task Reusing_a_key_on_another_endpoint_is_rejected_with_422()
    {
        var (from, to) = (await Api.CreateFundedAccountAsync(10_000), await Api.CreateAccountAsync());
        var key = Guid.NewGuid().ToString();
        var transfer = await LedgerApi.ReadAsync<TransactionResponse>(await Api.TransferAsync(from.Id, to.Id, 100, idempotencyKey: key));

        var response = await Api.ReverseAsync(transfer.Id, idempotencyKey: key);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ProblemResponse.ReadAsync(response)).ErrorCode.ShouldBe("idempotency_key_reused");
    }

    [Fact]
    public async Task Retrying_a_reversal_with_its_key_replays_it_instead_of_returning_409()
    {
        var (from, to) = (await Api.CreateFundedAccountAsync(10_000), await Api.CreateAccountAsync());
        var transfer = await Api.TransferOkAsync(from.Id, to.Id, 100);
        var key = Guid.NewGuid().ToString();

        var first = await Api.ReverseAsync(transfer.Id, idempotencyKey: key);
        var retry = await Api.ReverseAsync(transfer.Id, idempotencyKey: key);
        var newAttempt = await Api.ReverseAsync(transfer.Id); // a different key: a genuinely new request

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await retry.Content.ReadAsStringAsync(Ct)).ShouldBe(await first.Content.ReadAsStringAsync(Ct));
        newAttempt.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_rejected_request_is_not_remembered_so_its_key_can_be_retried()
    {
        var funding = await Api.CreateAccountAsync(Domain.AccountType.Equity);
        var wallet = await Api.CreateAccountAsync();
        var other = await Api.CreateAccountAsync();
        var key = Guid.NewGuid().ToString();

        var rejected = await Api.TransferAsync(wallet.Id, other.Id, 500, idempotencyKey: key);
        await Api.TransferOkAsync(funding.Id, wallet.Id, 1_000);
        var retried = await Api.TransferAsync(wallet.Id, other.Id, 500, idempotencyKey: key);

        rejected.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        retried.StatusCode.ShouldBe(HttpStatusCode.Created);
        retried.Headers.Contains("Idempotent-Replayed").ShouldBeFalse();
        (await Api.BalanceAsync(other.Id)).ShouldBe(500);
    }

    [Theory]
    [InlineData(null, "idempotency_key_required")]
    [InlineData("has space", "invalid_idempotency_key")]
    public async Task A_missing_or_malformed_key_is_rejected_with_400(string? key, string errorCode)
    {
        var (from, to) = (await Api.CreateFundedAccountAsync(10_000), await Api.CreateAccountAsync());
        var body = $$"""{"fromAccountId":"{{from.Id}}","toAccountId":"{{to.Id}}","amount":100,"currency":"EUR"}""";

        var response = await PostRawAsync("/transfers", body, key);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemResponse.ReadAsync(response)).ErrorCode.ShouldBe(errorCode);
        await ShouldHaveTransfers(0);
    }

    [Fact]
    public async Task A_key_longer_than_255_characters_is_rejected() =>
        (await Api.TransferAsync(Guid.NewGuid(), Guid.NewGuid(), 1, idempotencyKey: new string('k', 256)))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

    [Fact]
    public async Task Parallel_duplicates_with_the_same_key_create_exactly_one_entry()
    {
        // A client times out and retries aggressively: 20 identical requests with one key arrive at once.
        var (from, to) = (await Api.CreateFundedAccountAsync(10_000), await Api.CreateAccountAsync());
        var key = Guid.NewGuid().ToString();

        var responses = await RunConcurrentlyAsync(20, _ => Api.TransferAsync(from.Id, to.Id, 700, idempotencyKey: key));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync(Ct)));
        bodies.Distinct().Count().ShouldBe(1);
        responses.Count(r => !r.Headers.Contains("Idempotent-Replayed")).ShouldBe(1);
        (await Api.BalanceAsync(from.Id)).ShouldBe(9_300);
        (await Api.BalanceAsync(to.Id)).ShouldBe(700);
        await ShouldHaveTransfers(1);
        (await Api.ReconcileAsync()).IsConsistent.ShouldBeTrue();
    }

    [Fact]
    public async Task Parallel_different_requests_with_the_same_key_let_exactly_one_through()
    {
        var (from, to) = (await Api.CreateFundedAccountAsync(10_000), await Api.CreateAccountAsync());
        var key = Guid.NewGuid().ToString();

        var responses = await RunConcurrentlyAsync(20, i => Api.TransferAsync(from.Id, to.Id, 100 + i, idempotencyKey: key));

        var created = responses.Where(r => r.StatusCode == HttpStatusCode.Created).ToList();
        responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity).ShouldBe(19);
        var winner = await LedgerApi.ReadAsync<TransactionResponse>(created.ShouldHaveSingleItem());
        (await Api.BalanceAsync(to.Id)).ShouldBe(winner.TotalAmount);
        await ShouldHaveTransfers(1);
    }

    private async Task<HttpResponseMessage> PostRawAsync(string url, string json, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }

        return await Client.SendAsync(request, Ct);
    }

    /// <summary>Entries other than the funding entries created by <see cref="LedgerApi.CreateFundedAccountAsync"/>.</summary>
    private async Task ShouldHaveTransfers(int expected)
    {
        await using var scope = CreateDbScope();
        (await scope.Db.JournalEntries.CountAsync(e => e.Description == "Transfer", Ct)).ShouldBe(expected + 1); // +1: funding
        (await scope.Db.Set<Api.Features.Idempotency.IdempotencyRecord>().CountAsync(Ct)).ShouldBe(expected + 1);
    }

    private static async Task<HttpResponseMessage[]> RunConcurrentlyAsync(int count, Func<int, Task<HttpResponseMessage>> request)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, count).Select(async i =>
        {
            await gate.Task;
            return await request(i);
        }).ToList();

        gate.SetResult();
        return await Task.WhenAll(tasks);
    }
}
