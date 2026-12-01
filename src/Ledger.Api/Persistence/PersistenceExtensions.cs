using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Persistence;

internal static class PersistenceExtensions
{
    public static IServiceCollection AddLedgerPersistence(this IServiceCollection services)
    {
        // The connection string is resolved lazily so that hosts which override configuration late
        // (WebApplicationFactory in the integration tests) are picked up.
        services.AddDbContext<LedgerDbContext>((sp, options) =>
            options.UseSqlServer(GetConnectionString(sp.GetRequiredService<IConfiguration>())));
        return services;
    }

    private static string GetConnectionString(IConfiguration configuration) =>
        configuration.GetConnectionString("Ledger")
        ?? throw new InvalidOperationException("Connection string 'Ledger' is not configured.");

    /// <summary>
    /// Applies pending migrations when <c>Database:ApplyMigrationsOnStartup</c> is true (local dev, compose, tests).
    /// In production, migrations should run once from the deployment pipeline (e.g. an EF migration bundle),
    /// not concurrently from every starting instance.
    /// </summary>
    public static async Task ApplyMigrationsIfEnabledAsync(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
        await db.Database.MigrateAsync();
    }
}
