var builder = Host.CreateApplicationBuilder(args);

// The TransactionPosted consumer (with message-id deduplication) is added in phase 5.

var host = builder.Build();
host.Run();
