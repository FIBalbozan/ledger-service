using System.Text.Json.Serialization;
using Ledger.Api.ErrorHandling;
using Ledger.Api.Features.Accounts;
using Ledger.Api.Features.Idempotency;
using Ledger.Api.Features.Outbox;
using Ledger.Api.Features.Reconciliation;
using Ledger.Api.Features.Transactions;
using Ledger.Api.Observability;
using Ledger.Api.Persistence;
using Ledger.ServiceDefaults;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.AddLedgerObservability(
    "ledger-api",
    tracing => tracing.AddAspNetCoreInstrumentation(o => o.Filter = http => !http.Request.Path.StartsWithSegments("/health")),
    metrics => metrics.AddAspNetCoreInstrumentation().AddMeter(LedgerMetrics.MeterName));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LedgerMetrics>();
builder.Services.AddLedgerPersistence();

builder.Services.AddOptions<PostingOptions>()
    .BindConfiguration(PostingOptions.SectionName)
    .Validate(o => o.MaxAttempts >= 1, "Posting:MaxAttempts must be at least 1.")
    .ValidateOnStart();
builder.Services.AddScoped<PostingService>();
builder.Services.AddScoped<ReconciliationService>();
builder.Services.AddSingleton<IdempotencyContextFactory>();
builder.Services.AddLedgerMessaging(builder.Configuration);
builder.Services.AddLedgerHealthChecks();

// Errors: every failure is an RFC 9457 ProblemDetails response (with traceId).
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    var json = options.SerializerOptions;
    json.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
    // Strict input for a financial API: missing required fields, nulls in non-nullable properties and
    // unknown properties (typos such as "allowNegative") are rejected with 400 instead of silently defaulting.
    json.RespectNullableAnnotations = true;
    json.RespectRequiredConstructorParameters = true;
    json.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
});

builder.Services.AddOpenApi();

var app = builder.Build();

// One structured log event per request (method, path, status, elapsed), instead of the framework's chatty logs.
app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate = "HTTP {RequestMethod:l} {RequestPath:l} responded {StatusCode} in {Elapsed:0.0} ms";
    options.GetLevel = (http, _, exception) =>
        exception is not null || http.Response.StatusCode >= 500 ? Serilog.Events.LogEventLevel.Error
        : http.Request.Path.StartsWithSegments("/health") ? Serilog.Events.LogEventLevel.Verbose
        : Serilog.Events.LogEventLevel.Information;
});

app.UseExceptionHandler();
app.UseStatusCodePages();

// API docs: on in Development by default, switchable with OpenApi:Enabled (docker compose turns it on).
if (app.Configuration.GetValue("OpenApi:Enabled", app.Environment.IsDevelopment()))
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.MapLedgerHealthChecks();
app.MapAccountEndpoints();
app.MapTransactionEndpoints();
app.MapReconciliationEndpoints();

await app.ApplyMigrationsIfEnabledAsync();
await app.RunAsync();

/// <summary>Entry point marker, made public so integration tests can host the API.</summary>
public partial class Program;
