using Ledger.Api.ErrorHandling;
using Ledger.Api.Persistence;
using Ledger.Domain;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Features.Accounts;

internal static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/accounts").WithTags("Accounts");

        group.MapPost("/", CreateAccount)
            .WithName(nameof(CreateAccount))
            .WithSummary("Open a new account")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{id:guid}", GetAccount)
            .WithName(nameof(GetAccount))
            .WithSummary("Get an account");

        group.MapGet("/{id:guid}/balance", GetBalance)
            .WithName(nameof(GetBalance))
            .WithSummary("Get the cached balance of an account");

        group.MapGet("/{id:guid}/entries", GetStatement)
            .WithName(nameof(GetStatement))
            .WithSummary("List the account's postings, newest first (cursor-paged)")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        return app;
    }

    private static async Task<Results<Ok<AccountStatementResponse>, ProblemHttpResult>> GetStatement(
        Guid id,
        int? limit,
        string? cursor,
        LedgerDbContext db,
        CancellationToken cancellationToken)
    {
        var statement = await AccountStatement.ReadAsync(db, id, limit, cursor, cancellationToken);
        return statement is null ? AccountNotFound(id) : TypedResults.Ok(statement);
    }

    private static async Task<Results<Created<AccountResponse>, ProblemHttpResult>> CreateAccount(
        CreateAccountRequest request,
        LedgerDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        // Validation happens in the domain; a DomainException becomes a 422 in DomainExceptionHandler.
        var account = Account.Open(
            request.Code,
            request.Name,
            request.Type,
            Currency.FromCode(request.Currency),
            request.AllowNegativeBalance,
            clock.GetUtcNow());

        db.Accounts.Add(account);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation("IX_Accounts_Code"))
        {
            // No "does the code exist?" query first: that check-then-insert would race. The unique index is
            // the single source of truth, and two concurrent requests for the same code get one 201 and one 409.
            return ApiProblems.Conflict(
                ApiErrors.DuplicateAccountCode,
                "Account code already exists",
                $"An account with code '{account.Code}' already exists.");
        }

        return TypedResults.Created($"/accounts/{account.Id}", AccountResponse.From(account));
    }

    private static async Task<Results<Ok<AccountResponse>, ProblemHttpResult>> GetAccount(
        Guid id,
        LedgerDbContext db,
        CancellationToken cancellationToken)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        return account is null
            ? AccountNotFound(id)
            : TypedResults.Ok(AccountResponse.From(account));
    }

    private static async Task<Results<Ok<AccountBalanceResponse>, ProblemHttpResult>> GetBalance(
        Guid id,
        LedgerDbContext db,
        CancellationToken cancellationToken)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        return account is null
            ? AccountNotFound(id)
            : TypedResults.Ok(new AccountBalanceResponse(
                account.Id,
                account.Currency.Code,
                account.Currency.MinorUnits,
                account.NormalSide,
                account.Balance));
    }

    private static ProblemHttpResult AccountNotFound(Guid id) =>
        ApiProblems.NotFound(ApiErrors.AccountNotFound, $"Account {id} does not exist.");
}
