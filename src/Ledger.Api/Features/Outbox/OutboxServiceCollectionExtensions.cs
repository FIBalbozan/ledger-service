using MassTransit;

namespace Ledger.Api.Features.Outbox;

internal static class OutboxServiceCollectionExtensions
{
    /// <summary>
    /// Registers MassTransit (RabbitMQ, publish only) and the hand-written outbox dispatcher.
    /// </summary>
    /// <remarks>
    /// MassTransit's own EF Core outbox is not used on purpose: this project shows the mechanism explicitly
    /// (see the README for the comparison). MassTransit is used only as the publishing client: topology,
    /// serialization and publisher confirms.
    /// </remarks>
    public static IServiceCollection AddLedgerMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OutboxOptions>()
            .BindConfiguration(OutboxOptions.SectionName)
            .Validate(o => o.BatchSize > 0 && o.MaxAttempts > 0 && o.LeaseDuration > TimeSpan.Zero, "Invalid Outbox settings.")
            .ValidateOnStart();

        services.AddScoped<OutboxDispatcher>();
        services.AddHostedService<OutboxDispatcherService>();

        services.AddMassTransit(bus =>
        {
            bus.UsingRabbitMq((context, rabbit) =>
            {
                var connectionString = context.GetRequiredService<IConfiguration>().GetConnectionString("RabbitMq")
                    ?? throw new InvalidOperationException("Connection string 'RabbitMq' is not configured.");
                rabbit.Host(new Uri(connectionString));
                rabbit.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
