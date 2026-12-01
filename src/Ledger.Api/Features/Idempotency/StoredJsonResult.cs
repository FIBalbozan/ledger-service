namespace Ledger.Api.Features.Idempotency;

/// <summary>
/// The outcome of an idempotent request: the exact status, body and Location that were (or are now) stored.
/// </summary>
internal sealed record IdempotentResponse(int StatusCode, string Body, string Location, bool Replayed);

/// <summary>
/// Writes a stored JSON response as-is. Both the first response and every replay go through this, so a client
/// retrying a request receives exactly the same bytes as the original response.
/// </summary>
internal sealed class StoredJsonResult(IdempotentResponse response) : IResult
{
    public Task ExecuteAsync(HttpContext httpContext)
    {
        var http = httpContext.Response;
        http.StatusCode = response.StatusCode;
        http.Headers.Location = response.Location;
        if (response.Replayed)
        {
            http.Headers[IdempotencyHeaders.Replayed] = "true";
        }

        http.ContentType = "application/json; charset=utf-8";
        return http.WriteAsync(response.Body, httpContext.RequestAborted);
    }
}
