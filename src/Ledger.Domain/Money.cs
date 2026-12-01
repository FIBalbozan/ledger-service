namespace Ledger.Domain;

/// <summary>
/// Rules for monetary amounts. Amounts are always <see cref="long"/> integers in the currency's
/// minor unit (e.g. cents), never floating point and never <see cref="decimal"/> in the ledger core.
/// </summary>
public static class Money
{
    /// <summary>
    /// Largest amount a single journal line may carry: 2^53 - 1, the largest integer a JavaScript
    /// (IEEE 754 double) client can represent exactly. Keeping amounts below it means API consumers
    /// never silently lose precision when parsing our JSON. For EUR that is ~90 trillion euros.
    /// </summary>
    public const long MaxAmount = 9_007_199_254_740_991;

    /// <summary>Validates that <paramref name="amount"/> is a positive amount within limits.</summary>
    public static void EnsureValidAmount(long amount)
    {
        if (amount is <= 0 or > MaxAmount)
        {
            throw new DomainException(
                DomainErrors.InvalidAmount,
                $"Amount must be between 1 and {MaxAmount} minor units, but was {amount}.");
        }
    }
}
