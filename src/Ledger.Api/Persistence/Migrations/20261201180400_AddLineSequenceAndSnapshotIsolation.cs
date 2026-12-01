using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ledger.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261201180400_AddLineSequenceAndSnapshotIsolation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_JournalLines_AccountId_EntryId",
            table: "JournalLines");

        migrationBuilder.AddColumn<long>(
            name: "Sequence",
            table: "JournalLines",
            type: "bigint",
            nullable: false,
            defaultValue: 0L)
            .Annotation("SqlServer:Identity", "1, 1");

        migrationBuilder.AddUniqueConstraint(
            name: "AK_JournalLines_Sequence",
            table: "JournalLines",
            column: "Sequence");

        migrationBuilder.CreateIndex(
            name: "IX_JournalLines_AccountId_Sequence",
            table: "JournalLines",
            columns: new[] { "AccountId", "Sequence" },
            descending: new[] { false, true })
            .Annotation("SqlServer:Include", new[] { "EntryId", "Direction", "Amount" });

        // Lets reconciliation read a consistent point-in-time view (SNAPSHOT isolation) without blocking
        // or being blocked by concurrent postings. ALTER DATABASE cannot run inside a transaction.
        migrationBuilder.Sql("ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;", suppressTransaction: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION OFF;", suppressTransaction: true);

        migrationBuilder.DropUniqueConstraint(
            name: "AK_JournalLines_Sequence",
            table: "JournalLines");

        migrationBuilder.DropIndex(
            name: "IX_JournalLines_AccountId_Sequence",
            table: "JournalLines");

        migrationBuilder.DropColumn(
            name: "Sequence",
            table: "JournalLines");

        migrationBuilder.CreateIndex(
            name: "IX_JournalLines_AccountId_EntryId",
            table: "JournalLines",
            columns: new[] { "AccountId", "EntryId" })
            .Annotation("SqlServer:Include", new[] { "Direction", "Amount" });
    }
}
