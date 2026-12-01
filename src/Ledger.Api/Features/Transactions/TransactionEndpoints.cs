using Ledger.Api.ErrorHandling;
using Ledger.Api.Persistence;
using Ledger.Domain;
using Microsoft.AspNetCore.Http.HttpResults;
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
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        transactions.MapGet("/{id:guid}", GetTransaction)
            .WithName(nameof(GetTransaction))
            .WithSummary("Get a journal entry");

        transactions.MapPost("/{id:guid}/reverse", ReverseTransaction)
            .WithName(nameof(ReverseTransaction))
            .WithSummary("Post the entry that exactly cancels a previous one")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        app.MapPost("/transfers", PostTransfer)
            .WithTags("Transfers")
            .WithName(nameof(PostTransfer))
            .WithSummary("Move money between two accounts (a two-line journal entry)")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return app;
    }

    private static async Task<Created<TransactionResponse>> PostTransaction(
        PostTransactionRequest request,
        PostingService posting,
        CancellationToken cancellationToken)
    {
        var lines = request.Lines.Select(l => new PostingLine(l.AccountId, l.Direction, l.Amount)).ToList();
        var entry = await posting.PostAsync(request.Description, Currency.FromCode(request.Currency), lines, cancellationToken);
        return Created(entry);
    }

    private static async Task<Created<TransactionResponse>> PostTransfer(
        TransferRequest request,
        PostingService posting,
        CancellationToken cancellationToken)
    {
        // A transfer is just a two-line entry: debit the destination, credit the source.
        var entry = await posting.PostAsync(
            request.Description ?? "Transfer",
            Currency.FromCode(request.Currency),
            [PostingLine.Debit(request.ToAccountId, request.Amount), PostingLine.Credit(request.FromAccountId, request.Amount)],
            cancellationToken);
        return Created(entry);
    }

    private static async Task<Created<TransactionResponse>> ReverseTransaction(
        Guid id,
        ReverseTransactionRequest? request,
        PostingService posting,
        CancellationToken cancellationToken)
    {
        var reversal = await posting.ReverseAsync(id, request?.Description, cancellationToken);
        return Created(reversal);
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

    private static Created<TransactionResponse> Created(JournalEntry entry) =>
        TypedResults.Created($"/transactions/{entry.Id}", TransactionResponse.From(entry));
}
