using Ledger.Api.ErrorHandling;
using Ledger.Api.Features.Idempotency;
using Ledger.Api.Persistence;
using Ledger.Domain;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Features.Transactions;

internal static class TransactionEndpoints
{
    public static IEndpointRouteBuilder MapTransactionEndpoints(this IEndpointRouteBuilder app)
    {
        var transactions = app.MapGroup("/transactions").WithTags("Transactions");

        transactions.MapPost("/", PostTransaction)
            .WithName(nameof(PostTransaction))
            .WithSummary("Post a balanced journal entry")
            .WithDescription(IdempotencyDescription)
            .Produces<TransactionResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        transactions.MapGet("/{id:guid}", GetTransaction)
            .WithName(nameof(GetTransaction))
            .WithSummary("Get a journal entry");

        transactions.MapPost("/{id:guid}/reverse", ReverseTransaction)
            .WithName(nameof(ReverseTransaction))
            .WithSummary("Post the entry that exactly cancels a previous one")
            .WithDescription(IdempotencyDescription)
            .Produces<TransactionResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        app.MapPost("/transfers", PostTransfer)
            .WithTags("Transfers")
            .WithName(nameof(PostTransfer))
            .WithSummary("Move money between two accounts (a two-line journal entry)")
            .WithDescription(IdempotencyDescription)
            .Produces<TransactionResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return app;
    }

    private const string IdempotencyDescription =
        "Requires an `Idempotency-Key` header (a new random value, e.g. a UUID, per operation). " +
        "Retrying with the same key and the same request returns the original response (with `Idempotent-Replayed: true`) " +
        "and creates no new entry; the same key with a different request returns 422 `idempotency_key_reused`.";

    private static async Task<StoredJsonResult> PostTransaction(
        PostTransactionRequest request,
        [FromHeader(Name = IdempotencyHeaders.Key)] string? idempotencyKey,
        HttpRequest http,
        IdempotencyContextFactory idempotency,
        PostingService posting,
        CancellationToken cancellationToken)
    {
        var context = idempotency.Create(http, idempotencyKey, request);
        var lines = request.Lines.Select(l => new PostingLine(l.AccountId, l.Direction, l.Amount)).ToList();
        return new StoredJsonResult(await posting.PostAsync(request.Description, Currency.FromCode(request.Currency), lines, context, cancellationToken));
    }

    private static async Task<StoredJsonResult> PostTransfer(
        TransferRequest request,
        [FromHeader(Name = IdempotencyHeaders.Key)] string? idempotencyKey,
        HttpRequest http,
        IdempotencyContextFactory idempotency,
        PostingService posting,
        CancellationToken cancellationToken)
    {
        var context = idempotency.Create(http, idempotencyKey, request);

        // A transfer is just a two-line entry: debit the destination, credit the source.
        var response = await posting.PostAsync(
            request.Description ?? "Transfer",
            Currency.FromCode(request.Currency),
            [PostingLine.Debit(request.ToAccountId, request.Amount), PostingLine.Credit(request.FromAccountId, request.Amount)],
            context,
            cancellationToken);
        return new StoredJsonResult(response);
    }

    private static async Task<StoredJsonResult> ReverseTransaction(
        Guid id,
        ReverseTransactionRequest? request,
        [FromHeader(Name = IdempotencyHeaders.Key)] string? idempotencyKey,
        HttpRequest http,
        IdempotencyContextFactory idempotency,
        PostingService posting,
        CancellationToken cancellationToken)
    {
        // An empty body and {} mean the same thing, so they must produce the same fingerprint.
        request ??= new ReverseTransactionRequest();
        var context = idempotency.Create(http, idempotencyKey, request);
        return new StoredJsonResult(await posting.ReverseAsync(id, request.Description, context, cancellationToken));
    }

    private static async Task<Results<Ok<TransactionResponse>, ProblemHttpResult>> GetTransaction(
        Guid id,
        LedgerDbContext db,
        CancellationToken cancellationToken)
    {
        var entry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        return entry is null
            ? ApiProblems.NotFound(ApiErrors.TransactionNotFound, $"Transaction {id} does not exist.")
            : TypedResults.Ok(TransactionResponse.From(entry));
    }
}
