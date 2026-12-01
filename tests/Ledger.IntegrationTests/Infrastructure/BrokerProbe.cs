using System.Collections.Concurrent;
using Ledger.Contracts;
using MassTransit;

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>
/// An independent subscriber on the real broker that records every <see cref="TransactionPosted"/> delivery.
/// It has its own auto-deleted queue, so it sees all published messages without competing with other consumers;
/// tests filter by the transaction ids they created, because the broker is shared by parallel tests.
/// </summary>
public sealed class BrokerProbe : IAsyncDisposable
{
    private readonly IBusControl _bus;

    private BrokerProbe(IBusControl bus) => _bus = bus;

    public ConcurrentQueue<(Guid MessageId, TransactionPosted Message)> Received { get; } = new();

    public static async Task<BrokerProbe> StartAsync(string rabbitMqConnectionString)
    {
        BrokerProbe? probe = null;
        var bus = Bus.Factory.CreateUsingRabbitMq(rabbit =>
        {
            rabbit.Host(new Uri(rabbitMqConnectionString));
            rabbit.ReceiveEndpoint($"test-probe-{Guid.NewGuid():N}", endpoint =>
            {
                endpoint.AutoDelete = true;
                endpoint.Durable = false;
                endpoint.Handler<TransactionPosted>(context =>
                {
                    probe!.Received.Enqueue((context.MessageId!.Value, context.Message));
                    return Task.CompletedTask;
                });
            });
        });

        probe = new BrokerProbe(bus);
        // Returns once the queue exists and is bound to the TransactionPosted exchange,
        // so nothing published afterwards can be missed.
        await bus.StartAsync(TestContext.Current.CancellationToken);
        return probe;
    }

    /// <summary>Deliveries for the given transactions.</summary>
    public List<(Guid MessageId, TransactionPosted Message)> For(IReadOnlyCollection<Guid> transactionIds) =>
        [.. Received.Where(r => transactionIds.Contains(r.Message.TransactionId))];

    public async ValueTask DisposeAsync() => await _bus.StopAsync(CancellationToken.None);
}
