using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(Ledger.IntegrationTests.Infrastructure.SqlServerFixture))]

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>
/// One real SQL Server container for the whole test assembly. Each test gets its own database
/// on it (see <see cref="IntegrationTest"/>), so tests are isolated without paying a container start each.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    // Same image as docker-compose.yml, so tests run against what developers run locally.
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public string ConnectionStringFor(string database) =>
        new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = database }.ConnectionString;

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
