using System.Net;
using System.Text.Json;
using Ledger.Api.Features.Outbox;
using Ledger.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ledger.IntegrationTests.Operations;

public class HealthCheckTests(TestInfrastructure infrastructure) : IntegrationTest(infrastructure)
{
    [Fact]
    public async Task Liveness_does_not_depend_on_anything()
    {
        var response = await Client.GetAsync("/health/live", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadHealthAsync(response)).Status.ShouldBe("Healthy");
    }

    [Fact]
    public async Task Readiness_checks_sql_server_the_bus_and_the_outbox()
    {
        // The bus connects in the background after startup, so readiness may take a moment.
        HealthResponse? health = null;
        await Eventually.TrueAsync(
            async () =>
            {
                var response = await Client.GetAsync("/health/ready", Ct);
                health = await ReadHealthAsync(response);
                return response.StatusCode == HttpStatusCode.OK && health.Status == "Healthy";
            },
            "the instance is ready");

        health!.Checks.ShouldContainKey("sqlserver");
        health.Checks.ShouldContainKey("outbox");
        health.Checks.Keys.ShouldContain(k => k.Contains("masstransit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Parked_outbox_messages_make_the_instance_degraded_but_still_ready()
    {
        await using (var scope = CreateDbScope())
        {
            var message = new OutboxMessage(Guid.CreateVersion7(), "NoSuchMessageType", "{}", DateTimeOffset.UtcNow);
            scope.Db.OutboxMessages.Add(message);
            await scope.Db.SaveChangesAsync(Ct);
            await scope.Db.Database.ExecuteSqlAsync($"UPDATE OutboxMessages SET Attempts = 10", Ct);
        }

        HealthResponse? health = null;
        await Eventually.TrueAsync(
            async () =>
            {
                var response = await Client.GetAsync("/health/ready", Ct);
                health = await ReadHealthAsync(response);
                return response.StatusCode == HttpStatusCode.OK && health.Checks.GetValueOrDefault("outbox") == "Degraded";
            },
            "the outbox check reports Degraded with HTTP 200");

        health!.Status.ShouldBe("Degraded");
    }

    private static async Task<HealthResponse> ReadHealthAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var checks = json.RootElement.TryGetProperty("checks", out var c)
            ? c.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetProperty("status").GetString()!)
            : [];
        return new HealthResponse(json.RootElement.GetProperty("status").GetString()!, checks);
    }

    private sealed record HealthResponse(string Status, Dictionary<string, string> Checks);
}
