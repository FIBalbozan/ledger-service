using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Ledger.IntegrationTests.Infrastructure;

/// <summary>
/// One logger factory for every host the tests start, created once and never disposed.
/// </summary>
/// <remarks>
/// MassTransit keeps its logger in a static <c>LogContext</c>, pointing at the logger factory of the host
/// that configured it last. A production process has one host, so that is fine. The tests run many hosts in
/// parallel in one process: when one of them was disposed, another host's bus could log into the disposed
/// factory while stopping and fail with ObjectDisposedException. Sharing a single, never-disposed factory
/// removes the problem without changing production code.
/// </remarks>
public static class TestLogging
{
    public static readonly ILoggerFactory Factory = LoggerFactory.Create(logging => logging
        .SetMinimumLevel(LogLevel.Warning)
        .AddDebug());

    public static void UseSharedLoggerFactory(this IServiceCollection services) =>
        services.Replace(ServiceDescriptor.Singleton(Factory));
}
