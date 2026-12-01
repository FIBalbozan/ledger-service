using Ledger.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.ErrorHandling;

/// <summary>
/// Maps expected exceptions to RFC 9457 problem responses. Anything else falls through to the default
/// handler and becomes a 500 without internal details.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="DomainException"/> → 422. 400 is reserved for requests that are syntactically wrong
/// (malformed JSON, missing fields, unknown enum values), which never reach the domain. A well-formed request
/// that breaks a business rule (unbalanced entry, insufficient funds) is 422, as RFC 9110 describes it.</item>
/// <item><see cref="ApiException"/> → its own status (404, 409, ...).</item>
/// <item><see cref="DbUpdateConcurrencyException"/> that escaped the retry loop → 409 with Retry-After:
/// the request was valid but lost too many races; retrying it later is safe.</item>
/// </list>
/// </remarks>
internal sealed partial class ApiExceptionHandler(IProblemDetailsService problemDetails, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public const string ConcurrencyConflict = "concurrency_conflict";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        (int Status, string Title, string ErrorCode)? mapped = exception switch
        {
            DomainException e => (StatusCodes.Status422UnprocessableEntity, "The request violates a business rule", e.Code),
            ApiException e => (e.StatusCode, e.Title, e.ErrorCode),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "Concurrent update conflict", ConcurrencyConflict),
            _ => null,
        };

        if (mapped is not { } problem)
        {
            return false;
        }

        LogRejected(logger, problem.Status, problem.ErrorCode, exception.Message);

        var detail = exception is DbUpdateConcurrencyException
            ? "The accounts were modified concurrently too many times. The request had no effect and can be retried."
            : exception.Message;

        if (problem.Status == StatusCodes.Status409Conflict && exception is DbUpdateConcurrencyException)
        {
            httpContext.Response.Headers.RetryAfter = "1";
        }

        httpContext.Response.StatusCode = problem.Status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = problem.Status,
                Title = problem.Title,
                Detail = detail,
                Extensions = { [ApiProblems.ErrorCodeExtension] = problem.ErrorCode },
            },
        });
    }

    // Source-generated logging: no boxing or params-array allocation when the level is disabled.
    [LoggerMessage(Level = LogLevel.Information, Message = "Request rejected with {StatusCode} {ErrorCode}: {Reason}")]
    private static partial void LogRejected(ILogger logger, int statusCode, string errorCode, string reason);
}
