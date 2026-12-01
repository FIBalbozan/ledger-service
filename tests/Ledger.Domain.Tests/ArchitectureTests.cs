using System.Reflection;

namespace Ledger.Domain.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Domain_assembly_depends_only_on_the_base_class_library()
    {
        var domain = Assembly.Load("Ledger.Domain");

        var nonFrameworkReferences = domain.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(name => !name.StartsWith("System", StringComparison.Ordinal)
                           && name is not "netstandard" and not "mscorlib");

        nonFrameworkReferences.ShouldBeEmpty();
    }
}
