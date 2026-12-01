using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ledger.Api.ErrorHandling;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace Ledger.Api.Features.Idempotency;

/// <summary>The idempotency key of a request and the fingerprint of what was asked.</summary>
internal sealed record IdempotencyContext(string Key, string Fingerprint);

internal static class IdempotencyHeaders
{
    public const string Key = "Idempotency-Key";

    /// <summary>Set to <c>true</c> on responses that were replayed from a stored result.</summary>
    public const string Replayed = "Idempotent-Replayed";
}

/// <summary>Validates the <c>Idempotency-Key</c> header and fingerprints the request.</summary>
internal sealed class IdempotencyContextFactory(IOptions<JsonOptions> jsonOptions)
{
    private readonly JsonSerializerOptions _json = jsonOptions.Value.SerializerOptions;

    /// <remarks>
    /// The fingerprint hashes the method, the path (it identifies e.g. which transaction is reversed) and the
    /// <em>bound</em> request object re-serialized with the API's JSON settings, not the raw bytes. Two bodies
    /// that mean the same thing (different whitespace or property order, an omitted optional field versus its
    /// default) therefore count as the same request, while any change in meaning counts as a different one.
    /// </remarks>
    public IdempotencyContext Create(HttpRequest request, string? key, object? body)
    {
        if (string.IsNullOrEmpty(key))
        {
            throw ApiException.BadRequest(
                ApiErrors.IdempotencyKeyRequired,
                $"The {IdempotencyHeaders.Key} header is required for this endpoint. Use a new random value (e.g. a UUID) per operation and reuse it only when retrying that operation.");
        }

        if (key.Length > IdempotencyRecord.MaxKeyLength || !key.All(c => c is > ' ' and <= '~'))
        {
            throw ApiException.BadRequest(
                ApiErrors.InvalidIdempotencyKey,
                $"The {IdempotencyHeaders.Key} header must be 1-{IdempotencyRecord.MaxKeyLength} visible ASCII characters.");
        }

        var canonicalBody = body is null ? string.Empty : JsonSerializer.Serialize(body, body.GetType(), _json);
        var material = $"{request.Method.ToUpperInvariant()} {request.Path.Value?.ToLowerInvariant()}\n{canonicalBody}";
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));

        return new IdempotencyContext(key, fingerprint);
    }
}
