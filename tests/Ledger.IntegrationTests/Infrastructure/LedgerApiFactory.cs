using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>Hosts the real API in memory, pointed at a test database and the test broker.</summary>
public sealed class LedgerApiFactory(string connectionString, string rabbitMqConnectionString, IReadOnlyDictionary<string, string>? settings = null)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Ledger", connectionString);
        builder.UseSetting("ConnectionStrings:RabbitMq", rabbitMqConnectionString);
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");

        // Tests that are not about the outbox should not have a background loop publishing their entries;
        // outbox tests either drive OutboxDispatcher themselves or turn the loop back on via Settings.
        builder.UseSetting("Outbox:DispatcherEnabled", "false");
        builder.UseSetting("Serilog:MinimumLevel:Default", "Warning");

        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services => services.UseSharedLoggerFactory());
    }
}
