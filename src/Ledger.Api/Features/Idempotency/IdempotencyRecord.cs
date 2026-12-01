namespace Ledger.Api.Features.Idempotency;

/// <summary>
/// The stored outcome of a request made with an <c>Idempotency-Key</c>. It is written in the same database
/// transaction as the journal entry it describes, so "entry exists" and "key is recorded" are always both
/// true or both false; there is no in-progress state to time out or clean up.
/// </summary>
/// <remarks>
/// A persistence/HTTP concern, not a domain concept, so it lives in the API project rather than in Ledger.Domain.
/// </remarks>
internal sealed class IdempotencyRecord
{
    public const int MaxKeyLength = 255;

    public IdempotencyRecord(string key, string requestFingerprint, int statusCode, string responseBody, string location, Guid journalEntryId, DateTimeOffset createdAt)
    {
        Key = key;
        RequestFingerprint = requestFingerprint;
        StatusCode = statusCode;
        ResponseBody = responseBody;
        Location = location;
        JournalEntryId = journalEntryId;
        CreatedAt = createdAt;
    }

    /// <summary>The client-supplied key; the primary key, so concurrent duplicates collide in the database.</summary>
    public string Key { get; private set; }

    /// <summary>SHA-256 (hex) of method, path and canonical request body; detects a key reused for a different request.</summary>
    public string RequestFingerprint { get; private set; }

    public int StatusCode { get; private set; }

    /// <summary>The exact JSON body that was returned, replayed byte for byte.</summary>
    public string ResponseBody { get; private set; }

    public string Location { get; private set; }

    /// <summary>The entry this request created: links a key to the money movement it caused.</summary>
    public Guid JournalEntryId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}
