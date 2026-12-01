using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ledger.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261201175440_InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Accounts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Code = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Type = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                AllowNegativeBalance = table.Column<bool>(type: "bit", nullable: false),
                Balance = table.Column<long>(type: "bigint", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Accounts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "JournalEntries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                PostedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ReversalOfEntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_JournalEntries", x => x.Id);
                table.ForeignKey(
                    name: "FK_JournalEntries_JournalEntries_ReversalOfEntryId",
                    column: x => x.ReversalOfEntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "JournalLines",
            columns: table => new
            {
                EntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                LineNumber = table.Column<int>(type: "int", nullable: false),
                AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Direction = table.Column<string>(type: "varchar(8)", unicode: false, maxLength: 8, nullable: false),
                Amount = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_JournalLines", x => new { x.EntryId, x.LineNumber });
                table.CheckConstraint("CK_JournalLines_Amount_Positive", "[Amount] > 0");
                table.ForeignKey(
                    name: "FK_JournalLines_Accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "Accounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_JournalLines_JournalEntries_EntryId",
                    column: x => x.EntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Accounts_Code",
            table: "Accounts",
            column: "Code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_JournalEntries_PostedAt",
            table: "JournalEntries",
            column: "PostedAt");

        migrationBuilder.CreateIndex(
            name: "IX_JournalEntries_ReversalOfEntryId",
            table: "JournalEntries",
            column: "ReversalOfEntryId",
            unique: true,
            filter: "[ReversalOfEntryId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_JournalLines_AccountId_EntryId",
            table: "JournalLines",
            columns: new[] { "AccountId", "EntryId" })
            .Annotation("SqlServer:Include", new[] { "Direction", "Amount" });

        migrationBuilder.CreateIndex(
            name: "IX_JournalLines_EntryId_AccountId",
            table: "JournalLines",
            columns: new[] { "EntryId", "AccountId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "JournalLines");

        migrationBuilder.DropTable(
            name: "Accounts");

        migrationBuilder.DropTable(
            name: "JournalEntries");
    }
}
