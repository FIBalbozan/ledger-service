using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Persistence;

internal static class SqlServerErrors
{
    // 2627: violation of a PRIMARY KEY / UNIQUE constraint; 2601: duplicate key in a unique index.
    public static bool IsUniqueViolation(this DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2627 or 2601 };

    /// <summary>Whether the unique violation was raised by the named index or constraint.</summary>
    public static bool IsUniqueViolation(this DbUpdateException exception, string indexName) =>
        exception.IsUniqueViolation()
        && exception.InnerException!.Message.Contains(indexName, StringComparison.OrdinalIgnoreCase);
}
