using System.Text.Json;

namespace Ledger.Api.Features.Outbox;

/// <summary>
/// JSON settings for outbox payloads. Deliberately independent of the HTTP JSON options, so that a change to
/// the public API's formatting can never make stored, not-yet-published messages unreadable.
/// </summary>
internal static class OutboxJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
