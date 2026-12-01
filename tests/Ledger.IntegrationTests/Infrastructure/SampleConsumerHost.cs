using Ledger.SampleConsumer;
using Ledger.SampleConsumer.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>
/// Runs the real sample consumer (same registration as its Program.cs) in-process, with its own database
/// and a queue name unique to the test.
/// </summary>
public sealed class SampleConsumerHost : IAsyncDisposable
{
    private readonly IHost _host;

    private SampleConsumerHost(IHost host) => _host = host;

    public static async Task<SampleConsumerHost> StartAsync(TestInfrastructure infrastructure)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ConsumerDb"] = infrastructure.SqlConnectionStringFor($"consumer_test_{Guid.NewGuid():N}"),
            ["ConnectionStrings:RabbitMq"] = infrastructure.RabbitMqConnectionString,
            ["Consumer:QueueName"] = $"test-consumer-{Guid.NewGuid():N}",
        });
        builder.Services.AddSampleConsumer(builder.Configuration);
        builder.Services.UseSharedLoggerFactory();

        var host = builder.Build();
        await host.Services.MigrateConsumerDatabaseAsync();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return new SampleConsumerHost(host);
    }

    public async Task<T> QueryAsync<T>(Func<ConsumerDbContext, Task<T>> query)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<ConsumerDbContext>());
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
    }
}
