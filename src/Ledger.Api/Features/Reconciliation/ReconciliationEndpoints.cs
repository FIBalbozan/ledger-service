using Microsoft.AspNetCore.Http.HttpResults;

namespace Ledger.Api.Features.Reconciliation;

internal static class ReconciliationEndpoints
{
    public static IEndpointRouteBuilder MapReconciliationEndpoints(this IEndpointRouteBuilder app)
    {
        // An operational endpoint; in a real deployment it would sit behind admin authorization.
        app.MapGet("/reconciliation", Reconcile)
            .WithTags("Operations")
            .WithName(nameof(Reconcile))
            .WithSummary("Check cached balances against postings and debits against credits");

        return app;
    }

    private static async Task<Ok<ReconciliationReport>> Reconcile(ReconciliationService reconciliation, CancellationToken cancellationToken) =>
        TypedResults.Ok(await reconciliation.RunAsync(cancellationToken));
}
