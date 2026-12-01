using System.Text.Json;
using System.Text.Json.Serialization;
using Ledger.Api.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>
/// Base class for integration tests: every test gets a fresh database (created by the API's migrations
/// on startup) and an in-memory API host. Fresh databases make tests independent and parallel-safe,
/// at the cost of roughly a second of setup per test.
/// </summary>
public abstract class IntegrationTest(TestInfrastructure infrastructure) : IAsyncLifetime
{
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private LedgerApiFactory? _factory;

    protected LedgerApiFactory Factory => _factory ?? throw new InvalidOperationException("Test not initialized.");

    protected HttpClient Client { get; private set; } = null!;

    protected string ConnectionString { get; private set; } = null!;

    /// <summary>Configuration overrides for the hosted API (e.g. <c>Posting:MaxAttempts</c>).</summary>
    protected virtual IReadOnlyDictionary<string, string> Settings { get; } = new Dictionary<string, string>();

    /// <summary>Typed helpers for calling the API.</summary>
    protected LedgerApi Api { get; private set; } = null!;

    protected TestInfrastructure Infrastructure { get; } = infrastructure;

    public virtual ValueTask InitializeAsync()
    {
        ConnectionString = Infrastructure.SqlConnectionStringFor($"ledger_test_{Guid.NewGuid():N}");
        _factory = new LedgerApiFactory(ConnectionString, Infrastructure.RabbitMqConnectionString, Settings);
        Client = _factory.CreateClient(); // starts the host, which applies the migrations
        Api = new LedgerApi(Client);
        return ValueTask.CompletedTask;
    }

    public virtual async ValueTask DisposeAsync()
    {
        Client.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>A new DbContext (and scope) for arranging or asserting database state directly.</summary>
    protected DbScope CreateDbScope() => new(Factory.Services.CreateAsyncScope());

    protected static async Task<T> ReadAsync<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Json, TestContext.Current.CancellationToken))
        ?? throw new InvalidOperationException("Response body was empty.");

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected sealed class DbScope(AsyncServiceScope scope) : IAsyncDisposable
    {
        public LedgerDbContext Db { get; } = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();

        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }
}
