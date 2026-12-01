using Ledger.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Api.ErrorHandling;

/// <summary>
/// Turns a <see cref="DomainException"/> into a 422 Unprocessable Content problem response.
/// </summary>
/// <remarks>
/// 400 is reserved for requests that are syntactically wrong (malformed JSON, missing fields, unknown
/// enum values): those never reach the domain. A request that is well-formed but breaks a business rule
/// (unbalanced entry, insufficient funds, unsupported currency) is 422, as RFC 9110 describes it:
/// the server understood the content but cannot process it.
/// </remarks>
internal sealed partial class DomainExceptionHandler(IProblemDetailsService problemDetails, ILogger<DomainExceptionHandler> logger) : IExceptionHandler
{
    // Source-generated logging: no boxing or params-array allocation when the level is disabled.
    [LoggerMessage(Level = LogLevel.Information, Message = "Request rejected by domain rule {ErrorCode}: {Reason}")]
    private static partial void LogRejected(ILogger logger, string errorCode, string reason);

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not DomainException domainException)
        {
            return false;
        }

        LogRejected(logger, domainException.Code, domainException.Message);

        httpContext.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = "The request violates a business rule",
                Detail = domainException.Message,
                Extensions = { [ApiProblems.ErrorCodeExtension] = domainException.Code },
            },
        });
    }
}
