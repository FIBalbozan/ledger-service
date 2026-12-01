using System.Net;
using Ledger.Api.Features.Accounts;
using Ledger.Domain;
using Ledger.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ledger.IntegrationTests.Accounts;

public class AccountsApiTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    private static object NewAccount(string code = "ASSET-CASH-EUR", string currency = "EUR", string type = "Asset") =>
        new { code, name = "Cash", type, currency, allowNegativeBalance = false };

    [Fact]
    public async Task Creating_an_account_returns_201_with_location_and_body()
    {
        var response = await Client.PostAsJsonAsync("/accounts", NewAccount(), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var account = await ReadAsync<AccountResponse>(response);
        response.Headers.Location.ShouldBe(new Uri($"/accounts/{account.Id}", UriKind.Relative));
        account.Code.ShouldBe("ASSET-CASH-EUR");
        account.Name.ShouldBe("Cash");
        account.Type.ShouldBe(AccountType.Asset);
        account.Currency.ShouldBe("EUR");
        account.NormalSide.ShouldBe(EntryDirection.Debit);
        account.AllowNegativeBalance.ShouldBeFalse();
        account.Balance.ShouldBe(0);
    }

    [Fact]
    public async Task A_created_account_can_be_read_back()
    {
        var created = await ReadAsync<AccountResponse>(await Client.PostAsJsonAsync("/accounts", NewAccount(type: "Revenue"), Ct));

        var response = await Client.GetAsync($"/accounts/{created.Id}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var account = await ReadAsync<AccountResponse>(response);
        account.ShouldBe(created);
        account.NormalSide.ShouldBe(EntryDirection.Credit);
    }

    [Fact]
    public async Task The_balance_of_a_new_account_is_zero()
    {
        var created = await ReadAsync<AccountResponse>(await Client.PostAsJsonAsync("/accounts", NewAccount(currency: "JPY"), Ct));

        var balance = await ReadAsync<AccountBalanceResponse>(await Client.GetAsync($"/accounts/{created.Id}/balance", Ct));

        balance.ShouldBe(new AccountBalanceResponse(created.Id, "JPY", 0, EntryDirection.Debit, 0));
    }

    [Theory]
    [InlineData("/accounts/{0}")]
    [InlineData("/accounts/{0}/balance")]
    public async Task Unknown_accounts_return_404_problem(string urlTemplate)
    {
        var response = await Client.GetAsync(urlTemplate.Replace("{0}", Guid.CreateVersion7().ToString(), StringComparison.Ordinal), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var problem = await ProblemResponse.ReadAsync(response);
        problem.ErrorCode.ShouldBe("account_not_found");
        problem.TraceId.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task A_duplicate_code_returns_409()
    {
        (await Client.PostAsJsonAsync("/accounts", NewAccount(), Ct)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var response = await Client.PostAsJsonAsync("/accounts", NewAccount(currency: "USD"), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ProblemResponse.ReadAsync(response)).ErrorCode.ShouldBe("duplicate_account_code");
    }

    [Fact]
    public async Task Concurrent_requests_with_the_same_code_create_exactly_one_account()
    {
        const int requests = 10;
        using var start = new Barrier(requests);

        var responses = await Task.WhenAll(Enumerable.Range(0, requests).Select(_ => Task.Run(
            async () =>
            {
                start.SignalAndWait(Ct); // release all requests at the same moment
                return await Client.PostAsJsonAsync("/accounts", NewAccount("RACE-1"), Ct);
            },
            Ct)));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(requests - 1);
        await using var scope = CreateDbScope();
        (await scope.Db.Accounts.CountAsync(a => a.Code == "RACE-1", Ct)).ShouldBe(1);
    }

    [Theory]
    [InlineData("eur", "ACC-1", "invalid_currency")]
    [InlineData("XXX", "ACC-1", "invalid_currency")]
    [InlineData("EUR", "lower-case", "invalid_account_code")]
    [InlineData("EUR", "", "invalid_account_code")]
    public async Task Business_rule_violations_return_422_with_an_error_code(string currency, string code, string expectedErrorCode)
    {
        var response = await Client.PostAsJsonAsync("/accounts", NewAccount(code, currency), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ProblemResponse.ReadAsync(response)).ErrorCode.ShouldBe(expectedErrorCode);
    }

    [Theory]
    [InlineData("""{ "name": "Cash", "type": "Asset", "currency": "EUR" }""")] // missing code
    [InlineData("""{ "code": null, "name": "Cash", "type": "Asset", "currency": "EUR" }""")] // null in non-nullable
    [InlineData("""{ "code": "A1", "name": "Cash", "type": "Cash", "currency": "EUR" }""")] // unknown enum value
    [InlineData("""{ "code": "A1", "name": "Cash", "type": 1, "currency": "EUR" }""")] // enum as number
    [InlineData("""{ "code": "A1", "name": "Cash", "type": "Asset", "currency": "EUR", "allowNegative": true }""")] // typo
    [InlineData("""{ "code": "A1", """)] // malformed JSON
    public async Task Malformed_requests_return_400(string body)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        var response = await Client.PostAsync("/accounts", content, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemResponse.ReadAsync(response)).Status.ShouldBe(400);
    }
}
