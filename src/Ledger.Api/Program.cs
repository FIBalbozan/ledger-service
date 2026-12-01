using System.Text.Json.Serialization;
using Ledger.Api.ErrorHandling;
using Ledger.Api.Features.Accounts;
using Ledger.Api.Features.Idempotency;
using Ledger.Api.Features.Outbox;
using Ledger.Api.Features.Reconciliation;
using Ledger.Api.Features.Transactions;
using Ledger.Api.Persistence;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddLedgerPersistence();

builder.Services.AddOptions<PostingOptions>()
    .BindConfiguration(PostingOptions.SectionName)
    .Validate(o => o.MaxAttempts >= 1, "Posting:MaxAttempts must be at least 1.")
    .ValidateOnStart();
builder.Services.AddScoped<PostingService>();
builder.Services.AddScoped<ReconciliationService>();
builder.Services.AddSingleton<IdempotencyContextFactory>();
builder.Services.AddLedgerMessaging(builder.Configuration);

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

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.MapAccountEndpoints();
app.MapTransactionEndpoints();
app.MapReconciliationEndpoints();

await app.ApplyMigrationsIfEnabledAsync();
await app.RunAsync();

/// <summary>Entry point marker, made public so integration tests can host the API.</summary>
public partial class Program;
