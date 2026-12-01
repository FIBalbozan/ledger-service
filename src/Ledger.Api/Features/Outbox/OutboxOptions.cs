namespace Ledger.Api.Features.Outbox;

/// <summary>Outbox dispatcher settings (configuration section <c>Outbox</c>).</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>Whether this instance runs the background dispatcher loop. Every API instance may run it.</summary>
    public bool DispatcherEnabled { get; set; } = true;

    /// <summary>How long to wait before polling again when the last poll found nothing to do.</summary>
    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Maximum messages claimed per batch.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>
    /// How long a claimed batch belongs to its dispatcher. If the dispatcher dies, the messages become
    /// claimable again once the lease expires. Must comfortably exceed the time to publish one batch.
    /// </summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>After this many attempts a message is no longer retried and needs manual attention.</summary>
    public int MaxAttempts { get; set; } = 10;

    /// <summary>Delay after the first failed attempt; doubles per attempt up to <see cref="MaxRetryDelay"/>.</summary>
    public TimeSpan BaseRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The outbox health check reports Degraded when the oldest pending message is older than this.</summary>
    public TimeSpan BacklogWarningThreshold { get; set; } = TimeSpan.FromMinutes(5);
}
