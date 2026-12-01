using System.Net;
using Ledger.Domain;
using Ledger.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ledger.IntegrationTests.Transactions;

/// <summary>
/// Many requests hitting the same account at the same moment, against a real SQL Server.
/// Each test releases all requests together through a gate so that they genuinely overlap.
/// </summary>
public class ConcurrencyTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    private const int Requests = 50;

    // A generous retry budget so that losing a race never fails a request; results become deterministic.
    protected override IReadOnlyDictionary<string, string> Settings { get; } = new Dictionary<string, string>
    {
        ["Posting:MaxAttempts"] = "200",
    };

    [Fact]
    public async Task Parallel_transfers_from_one_account_never_overdraw_it()
    {
        // 1,000 in the account, 50 parallel transfers of 100: exactly 10 can succeed.
        var source = await Api.CreateFundedAccountAsync(1_000);
        var targets = await CreateAccountsAsync(Requests);

        var responses = await RunConcurrentlyAsync(i => Api.TransferAsync(source.Id, targets[i].Id, 100));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(10);
        responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity).ShouldBe(40);
        (await Api.BalanceAsync(source.Id)).ShouldBe(0);
        await ShouldBeConsistentAsync(expectedEntries: 1 + 10);
    }

    [Fact]
    public async Task Parallel_transfers_with_enough_funds_all_succeed_and_no_update_is_lost()
    {
        var source = await Api.CreateFundedAccountAsync(1_000_000);
        var targets = await CreateAccountsAsync(Requests);

        var responses = await RunConcurrentlyAsync(i => Api.TransferAsync(source.Id, targets[i].Id, i + 1));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
        var transferred = Enumerable.Range(1, Requests).Sum();
        (await Api.BalanceAsync(source.Id)).ShouldBe(1_000_000 - transferred);
        await ShouldBeConsistentAsync(expectedEntries: 1 + Requests);
    }

    [Fact]
    public async Task Opposite_transfers_between_two_accounts_do_not_deadlock_or_lose_money()
    {
        // A->B and B->A at the same time lock the same two rows; whatever order SQL Server takes the locks in,
        // a deadlock victim or a stale rowversion is retried, so every request still succeeds.
        var a = await Api.CreateFundedAccountAsync(100_000);
        var b = await Api.CreateFundedAccountAsync(100_000);

        var responses = await RunConcurrentlyAsync(i => i % 2 == 0
            ? Api.TransferAsync(a.Id, b.Id, 10)
            : Api.TransferAsync(b.Id, a.Id, 7));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
        (await Api.BalanceAsync(a.Id)).ShouldBe(100_000 - (25 * 10) + (25 * 7));
        (await Api.BalanceAsync(b.Id)).ShouldBe(100_000 + (25 * 10) - (25 * 7));
        await ShouldBeConsistentAsync(expectedEntries: 2 + Requests);
    }

    [Fact]
    public async Task Parallel_reversals_of_the_same_transaction_reverse_it_exactly_once()
    {
        var from = await Api.CreateFundedAccountAsync(10_000);
        var to = await Api.CreateAccountAsync();
        var transfer = await Api.TransferOkAsync(from.Id, to.Id, 4_000);

        var responses = await RunConcurrentlyAsync(_ => Api.ReverseAsync(transfer.Id), count: 20);

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(19);
        (await Api.BalanceAsync(from.Id)).ShouldBe(10_000);
        (await Api.BalanceAsync(to.Id)).ShouldBe(0);
        await ShouldBeConsistentAsync(expectedEntries: 1 + 1 + 1);
    }

    private async Task<List<Api.Features.Accounts.AccountResponse>> CreateAccountsAsync(int count)
    {
        var accounts = new List<Api.Features.Accounts.AccountResponse>(count);
        for (var i = 0; i < count; i++)
        {
            accounts.Add(await Api.CreateAccountAsync(AccountType.Asset));
        }

        return accounts;
    }

    /// <summary>Starts all requests, then releases them at once (no thread blocking, unlike a Barrier).</summary>
    private static async Task<HttpResponseMessage[]> RunConcurrentlyAsync(Func<int, Task<HttpResponseMessage>> request, int count = Requests)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, count)
            .Select(async i =>
            {
                await gate.Task;
                return await request(i);
            })
            .ToList();

        gate.SetResult();
        return await Task.WhenAll(tasks);
    }

    private async Task ShouldBeConsistentAsync(int expectedEntries)
    {
        var report = await Api.ReconcileAsync();
        report.IsConsistent.ShouldBeTrue();
        report.Mismatches.ShouldBeEmpty();

        await using var scope = CreateDbScope();
        (await scope.Db.JournalEntries.CountAsync(Ct)).ShouldBe(expectedEntries);
        (await scope.Db.Accounts.AnyAsync(a => !a.AllowNegativeBalance && a.Balance < 0, Ct)).ShouldBeFalse();
    }
}

/// <summary>
/// The same contention with the default retry budget: some requests may give up with 409, but whatever
/// happens the ledger stays consistent and the account is never overdrawn.
/// </summary>
public class ConcurrencyWithSmallRetryBudgetTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    protected override IReadOnlyDictionary<string, string> Settings { get; } = new Dictionary<string, string>
    {
        ["Posting:MaxAttempts"] = "2",
    };

    [Fact]
    public async Task Requests_that_exhaust_their_retries_get_409_and_leave_no_trace()
    {
        var source = await Api.CreateFundedAccountAsync(1_000_000);
        var target = await Api.CreateAccountAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 50).Select(async _ =>
        {
            await gate.Task;
            return await Api.TransferAsync(source.Id, target.Id, 100);
        }).ToList();

        gate.SetResult();
        var responses = await Task.WhenAll(tasks);

        var succeeded = responses.Count(r => r.StatusCode == HttpStatusCode.Created);
        var conflicts = responses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();
        (succeeded + conflicts.Count).ShouldBe(50);
        succeeded.ShouldBeGreaterThan(0);
        foreach (var conflict in conflicts)
        {
            conflict.Headers.RetryAfter.ShouldNotBeNull();
            (await ProblemResponse.ReadAsync(conflict)).ErrorCode.ShouldBe("concurrency_conflict");
        }

        (await Api.BalanceAsync(source.Id)).ShouldBe(1_000_000 - (100L * succeeded));
        (await Api.BalanceAsync(target.Id)).ShouldBe(100L * succeeded);
        (await Api.ReconcileAsync()).IsConsistent.ShouldBeTrue();
        await using var scope = CreateDbScope();
        (await scope.Db.JournalEntries.CountAsync(Ct)).ShouldBe(1 + succeeded);
    }
}
