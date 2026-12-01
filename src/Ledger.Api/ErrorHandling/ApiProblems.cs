using Microsoft.AspNetCore.Http.HttpResults;

namespace Ledger.Api.ErrorHandling;

/// <summary>
/// Builds RFC 9457 problem responses. Every problem carries an <c>errorCode</c> extension: a stable,
/// machine-readable code that clients can branch on, unlike the human-readable title and detail.
/// </summary>
internal static class ApiProblems
{
    public const string ErrorCodeExtension = "errorCode";

    public static ProblemHttpResult NotFound(string errorCode, string detail) =>
        Create(StatusCodes.Status404NotFound, "Resource not found", errorCode, detail);

    public static ProblemHttpResult Conflict(string errorCode, string title, string detail) =>
        Create(StatusCodes.Status409Conflict, title, errorCode, detail);

    public static ProblemHttpResult Create(int statusCode, string title, string errorCode, string detail) =>
        TypedResults.Problem(
            statusCode: statusCode,
            title: title,
            detail: detail,
            extensions: new Dictionary<string, object?> { [ErrorCodeExtension] = errorCode });
}

/// <summary>Error codes produced by the API layer (domain codes live in <see cref="Domain.DomainErrors"/>).</summary>
internal static class ApiErrors
{
    public const string AccountNotFound = "account_not_found";
    public const string DuplicateAccountCode = "duplicate_account_code";
    public const string UnknownAccount = "unknown_account";
    public const string TransactionNotFound = "transaction_not_found";
    public const string TransactionAlreadyReversed = "transaction_already_reversed";
    public const string InvalidCursor = "invalid_cursor";
    public const string InvalidPageSize = "invalid_page_size";
    public const string IdempotencyKeyRequired = "idempotency_key_required";
    public const string InvalidIdempotencyKey = "invalid_idempotency_key";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
}
