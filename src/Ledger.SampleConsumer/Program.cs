using Ledger.SampleConsumer;

// A minimal downstream service that consumes TransactionPosted events from the ledger.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSampleConsumer(builder.Configuration);

var host = builder.Build();

if (builder.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await host.Services.MigrateConsumerDatabaseAsync();
}

await host.RunAsync();
