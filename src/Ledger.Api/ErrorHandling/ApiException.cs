namespace Ledger.Api.ErrorHandling;

/// <summary>
/// A request failure decided by the application layer (not found, conflict, bad cursor, ...), carrying
/// the HTTP status and the stable error code to return. Business-rule violations use
/// <see cref="Domain.DomainException"/> instead.
/// </summary>
internal sealed class ApiException(int statusCode, string errorCode, string title, string detail) : Exception(detail)
{
    public int StatusCode { get; } = statusCode;

    public string ErrorCode { get; } = errorCode;

    public string Title { get; } = title;

    public static ApiException NotFound(string errorCode, string detail) =>
        new(StatusCodes.Status404NotFound, errorCode, "Resource not found", detail);

    public static ApiException Conflict(string errorCode, string title, string detail) =>
        new(StatusCodes.Status409Conflict, errorCode, title, detail);

    public static ApiException BadRequest(string errorCode, string detail) =>
        new(StatusCodes.Status400BadRequest, errorCode, "Invalid request", detail);

    public static ApiException Unprocessable(string errorCode, string title, string detail) =>
        new(StatusCodes.Status422UnprocessableEntity, errorCode, title, detail);
}
