using System.Text.Json;

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>The subset of an RFC 9457 problem response the tests assert on.</summary>
public sealed record ProblemResponse(int Status, string? Title, string? Detail, string? ErrorCode, string? TraceId)
{
    public static async Task<ProblemResponse> ReadAsync(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = document.RootElement;
        return new ProblemResponse(
            root.GetProperty("status").GetInt32(),
            Get(root, "title"),
            Get(root, "detail"),
            Get(root, "errorCode"),
            Get(root, "traceId"));
    }

    private static string? Get(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) ? value.GetString() : null;
}
