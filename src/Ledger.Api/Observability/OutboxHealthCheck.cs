using Ledger.Api.Features.Outbox;
using Ledger.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Ledger.Api.Observability;

/// <summary>
/// Reports <see cref="HealthStatus.Degraded"/> when events are not flowing: the oldest pending outbox message is
/// older than <see cref="OutboxOptions.BacklogWarningThreshold"/>, or messages were parked after exhausting their
/// attempts. Degraded, not Unhealthy: the API can still accept postings (the outbox exists precisely so that it
/// can), but someone should look at the broker or the dispatcher.
/// </summary>
internal sealed class OutboxHealthCheck(LedgerDbContext db, TimeProvider clock, IOptions<OutboxOptions> options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var maxAttempts = options.Value.MaxAttempts;
        var pending = db.OutboxMessages.AsNoTracking().Where(m => m.ProcessedAt == null);

        var oldestPending = await pending.Where(m => m.Attempts < maxAttempts)
            .OrderBy(m => m.OccurredAt)
            .Select(m => (DateTimeOffset?)m.OccurredAt)
            .FirstOrDefaultAsync(cancellationToken);
        var parked = await pending.CountAsync(m => m.Attempts >= maxAttempts, cancellationToken);

        var age = oldestPending is { } occurredAt ? clock.GetUtcNow() - occurredAt : TimeSpan.Zero;
        var data = new Dictionary<string, object>
        {
            ["oldestPendingAgeSeconds"] = Math.Round(age.TotalSeconds),
            ["parkedMessages"] = parked,
        };

        if (parked > 0)
        {
            return HealthCheckResult.Degraded($"{parked} outbox message(s) exhausted their publish attempts.", data: data);
        }

        return age > options.Value.BacklogWarningThreshold
            ? HealthCheckResult.Degraded($"The oldest unpublished outbox message is {age.TotalSeconds:F0} s old.", data: data)
            : HealthCheckResult.Healthy("Outbox is flowing.", data);
    }
}
