namespace Ledger.Api.Features.Transactions;

/// <summary>Retry policy for posting under optimistic concurrency (configuration section <c>Posting</c>).</summary>
public sealed class PostingOptions
{
    public const string SectionName = "Posting";

    /// <summary>Total attempts including the first one. A request that loses this many races gets a 409.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Base of the exponential backoff between attempts.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(10);

    /// <summary>Upper bound for a single backoff delay.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMilliseconds(250);
}
