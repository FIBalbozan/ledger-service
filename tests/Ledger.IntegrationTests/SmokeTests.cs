namespace Ledger.IntegrationTests;

// Placeholder; Testcontainers-based fixtures arrive in phase 2.
public class SmokeTests
{
    [Fact]
    public void Api_assembly_is_referenced() =>
        typeof(Program).Assembly.GetName().Name.ShouldBe("Ledger.Api");
}
