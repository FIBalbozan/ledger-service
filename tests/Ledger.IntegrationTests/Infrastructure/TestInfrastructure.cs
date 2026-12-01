using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Testcontainers.RabbitMq;

[assembly: AssemblyFixture(typeof(Ledger.IntegrationTests.Infrastructure.TestInfrastructure))]

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>
/// Real SQL Server and RabbitMQ containers shared by the whole test assembly, started in parallel.
/// Tests isolate themselves on top: a fresh database per test, and uniquely named queues.
/// </summary>
public sealed class TestInfrastructure : IAsyncLifetime
{
    // Same images as docker-compose.yml, so tests run against what developers run locally.
    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:4-management").Build();

    public string RabbitMqConnectionString => _rabbitMq.GetConnectionString();

    public string SqlConnectionStringFor(string database) =>
        new SqlConnectionStringBuilder(_sqlServer.GetConnectionString()) { InitialCatalog = database }.ConnectionString;

    public async ValueTask InitializeAsync() => await Task.WhenAll(_sqlServer.StartAsync(), _rabbitMq.StartAsync());

    public async ValueTask DisposeAsync()
    {
        await _sqlServer.DisposeAsync();
        await _rabbitMq.DisposeAsync();
    }
}
