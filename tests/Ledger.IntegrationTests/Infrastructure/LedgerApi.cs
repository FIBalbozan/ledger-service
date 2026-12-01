using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ledger.Api.Features.Accounts;
using Ledger.Api.Features.Reconciliation;
using Ledger.Api.Features.Transactions;
using Ledger.Domain;

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>Thin typed wrapper over the HTTP API so tests read as scenarios, not as plumbing.</summary>
public sealed class LedgerApi(HttpClient client)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private int _accountCounter;

    public async Task<AccountResponse> CreateAccountAsync(
        AccountType type = AccountType.Asset, bool allowNegative = false, string currency = "EUR", string? code = null)
    {
        code ??= $"{type.ToString().ToUpperInvariant()}-{Interlocked.Increment(ref _accountCounter)}";
        var response = await client.PostAsJsonAsync(
            "/accounts", new CreateAccountRequest(code, $"{type} {code}", type, currency, allowNegative), Json, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await ReadAsync<AccountResponse>(response);
    }

    /// <summary>An asset account holding <paramref name="balance"/>, funded from a new equity account.</summary>
    public async Task<AccountResponse> CreateFundedAccountAsync(long balance, string currency = "EUR")
    {
        var equity = await CreateAccountAsync(AccountType.Equity, currency: currency);
        var wallet = await CreateAccountAsync(AccountType.Asset, currency: currency);
        await TransferOkAsync(equity.Id, wallet.Id, balance, currency);
        return wallet;
    }

    /// <summary>Sends a POST with an <c>Idempotency-Key</c>: a fresh one unless the test supplies its own.</summary>
    public Task<HttpResponseMessage> PostWithKeyAsync<T>(string url, T body, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: Json) };
        request.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString());
        return client.SendAsync(request, Ct);
    }

    public Task<HttpResponseMessage> TransferAsync(
        Guid from, Guid to, long amount, string currency = "EUR", string? description = null, string? idempotencyKey = null) =>
        PostWithKeyAsync("/transfers", new TransferRequest(from, to, amount, currency, description), idempotencyKey);

    public async Task<TransactionResponse> TransferOkAsync(Guid from, Guid to, long amount, string currency = "EUR")
    {
        var response = await TransferAsync(from, to, amount, currency);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await ReadAsync<TransactionResponse>(response);
    }

    public Task<HttpResponseMessage> PostTransactionAsync(string currency, params PostingLineRequest[] lines) =>
        PostWithKeyAsync("/transactions", new PostTransactionRequest("Test entry", currency, lines));

    public Task<HttpResponseMessage> ReverseAsync(Guid transactionId, string? description = null, string? idempotencyKey = null) =>
        PostWithKeyAsync($"/transactions/{transactionId}/reverse", new ReverseTransactionRequest(description), idempotencyKey);

    public async Task<long> BalanceAsync(Guid accountId) =>
        (await client.GetFromJsonAsync<AccountBalanceResponse>($"/accounts/{accountId}/balance", Json, Ct))!.Balance;

    public async Task<ReconciliationReport> ReconcileAsync() =>
        (await client.GetFromJsonAsync<ReconciliationReport>("/reconciliation", Json, Ct))!;

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Json, Ct)) ?? throw new InvalidOperationException("Response body was empty.");
}
