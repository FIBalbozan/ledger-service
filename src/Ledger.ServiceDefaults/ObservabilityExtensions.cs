using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Compact;

namespace Ledger.ServiceDefaults;

public static class ObservabilityExtensions
{
    /// <summary>
    /// Structured logging (Serilog) and tracing/metrics (OpenTelemetry), configured the same way for every
    /// ledger service.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Logs go to stdout: human-readable in Development, compact JSON elsewhere (one event per line, with
    /// trace and span ids, ready for any log shipper). Levels come from the <c>Serilog</c> configuration section.</item>
    /// <item>Traces and metrics are exported over OTLP only when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set
    /// (e.g. to the Aspire dashboard in docker compose); otherwise they are collected nowhere and cost little.</item>
    /// </list>
    /// </remarks>
    public static IHostApplicationBuilder AddLedgerObservability(
        this IHostApplicationBuilder builder,
        string serviceName,
        Action<TracerProviderBuilder>? configureTracing = null,
        Action<MeterProviderBuilder>? configureMetrics = null)
    {
        var jsonLogs = builder.Configuration.GetValue("Logging:Json", !builder.Environment.IsDevelopment());

        builder.Services.AddSerilog((services, logger) =>
        {
            logger.ReadFrom.Configuration(builder.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Service", serviceName);

            if (jsonLogs)
            {
                logger.WriteTo.Console(new RenderedCompactJsonFormatter());
            }
            else
            {
                logger.WriteTo.Console(
                    outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}",
                    formatProvider: System.Globalization.CultureInfo.InvariantCulture);
            }
        });

        var telemetry = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing.AddHttpClientInstrumentation()
                    .AddSqlClientInstrumentation()
                    .AddSource("MassTransit");
                configureTracing?.Invoke(tracing);
            })
            .WithMetrics(metrics =>
            {
                metrics.AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddMeter("MassTransit");
                configureMetrics?.Invoke(metrics);
            });

        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            telemetry.UseOtlpExporter();
        }

        return builder;
    }
}
