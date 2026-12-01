using Ledger.SampleConsumer.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Ledger.SampleConsumer;

public static class SampleConsumerServiceCollectionExtensions
{
    /// <summary>
    /// Registers the consumer's database and its MassTransit receive endpoint. Shared by Program.cs and the
    /// integration tests, so the tests exercise the real wiring.
    /// </summary>
    public static IServiceCollection AddSampleConsumer(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<ConsumerDbContext>((sp, options) =>
            options.UseSqlServer(sp.GetRequiredService<IConfiguration>().GetConnectionString("ConsumerDb")
                ?? throw new InvalidOperationException("Connection string 'ConsumerDb' is not configured.")));

        var queueName = configuration["Consumer:QueueName"] ?? "ledger-account-activity";

        services.AddMassTransit(bus =>
        {
            bus.AddConsumer<TransactionPostedConsumer>();
            bus.UsingRabbitMq((context, rabbit) =>
            {
                var connectionString = context.GetRequiredService<IConfiguration>().GetConnectionString("RabbitMq")
                    ?? throw new InvalidOperationException("Connection string 'RabbitMq' is not configured.");
                rabbit.Host(new Uri(connectionString));

                rabbit.ReceiveEndpoint(queueName, endpoint =>
                {
                    // Transient failures (e.g. a race on the first insert of an account row) are retried in-process;
                    // after that MassTransit moves the message to the <queue>_error queue.
                    endpoint.UseMessageRetry(retry => retry.Intervals(100, 500, 1_000));
                    endpoint.ConfigureConsumer<TransactionPostedConsumer>(context);
                });
            });
        });

        return services;
    }

    public static async Task MigrateConsumerDatabaseAsync(this IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ConsumerDbContext>().Database.MigrateAsync();
    }
}
