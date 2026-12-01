using System.Collections.Frozen;
using Ledger.Contracts;
using Ledger.Domain;

namespace Ledger.Api.Features.Outbox;

/// <summary>
/// Maps the logical type names stored in the outbox to contract types. Storing a stable name instead of a CLR
/// type name means renaming or moving a class can never strand messages that are already in the table.
/// </summary>
internal static class OutboxMessageTypes
{
    public const string TransactionPosted = nameof(Contracts.TransactionPosted);

    private static readonly FrozenDictionary<string, Type> Types = new Dictionary<string, Type>
    {
        [TransactionPosted] = typeof(TransactionPosted),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static Type? Resolve(string name) => Types.GetValueOrDefault(name);

    public static TransactionPosted ToContract(JournalEntry entry) => new(
        entry.Id,
        entry.PostedAt,
        entry.Currency.Code,
        entry.Description,
        entry.ReversalOfEntryId,
        [.. entry.Lines.OrderBy(l => l.LineNumber).Select(l => new TransactionPostedLine(l.AccountId, l.Direction.ToString(), l.Amount))]);
}
