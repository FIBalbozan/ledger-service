namespace Ledger.Contracts;

/// <summary>
/// Published once (at least once, see remarks) for every journal entry the ledger commits, including reversals.
/// </summary>
/// <remarks>
/// <para>
/// Delivery is at-least-once: the same message can arrive more than once, always with the same
/// MessageId. Consumers must deduplicate by MessageId (or be naturally idempotent).
/// </para>
/// <para>
/// Ordering is not guaranteed, not even per account. Consumers that need order should use
/// <see cref="PostedAt"/> / <see cref="TransactionId"/> and tolerate gaps.
/// </para>
/// <para>
/// The contract only uses primitive types (no reference to Ledger.Domain), so consumers do not depend on
/// the ledger's internals. Evolve it by adding optional members; breaking changes need a new message type.
/// </para>
/// </remarks>
/// <param name="ReversalOfTransactionId">Set when this entry reverses an earlier one.</param>
/// <param name="Lines">The postings; amounts in minor units of <paramref name="Currency"/>.</param>
public sealed record TransactionPosted(
    Guid TransactionId,
    DateTimeOffset PostedAt,
    string Currency,
    string Description,
    Guid? ReversalOfTransactionId,
    IReadOnlyList<TransactionPostedLine> Lines);

/// <param name="Direction"><c>Debit</c> or <c>Credit</c>.</param>
/// <param name="Amount">Positive amount in minor units.</param>
public sealed record TransactionPostedLine(Guid AccountId, string Direction, long Amount);
