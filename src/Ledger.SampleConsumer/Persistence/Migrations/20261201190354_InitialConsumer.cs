using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ledger.SampleConsumer.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261201190354_InitialConsumer : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AccountActivity",
            columns: table => new
            {
                AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PostingCount = table.Column<int>(type: "int", nullable: false),
                LastTransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccountActivity", x => x.AccountId);
            });

        migrationBuilder.CreateTable(
            name: "ProcessedMessages",
            columns: table => new
            {
                MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MessageType = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                ProcessedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProcessedMessages", x => x.MessageId);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AccountActivity");

        migrationBuilder.DropTable(
            name: "ProcessedMessages");
    }
}
