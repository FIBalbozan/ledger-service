using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>Hosts the real API in memory, pointed at a test database.</summary>
public sealed class LedgerApiFactory(string connectionString) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Ledger", connectionString);
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");
    }
}
