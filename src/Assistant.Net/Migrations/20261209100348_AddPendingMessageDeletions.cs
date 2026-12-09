using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Assistant.Net.Migrations;

/// <inheritdoc />
public partial class _20261209100348_AddPendingMessageDeletions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PendingMessageDeletions",
            columns: table => new
            {
                MessageId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                ChannelId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                WebhookId = table.Column<decimal>(type: "numeric(20,0)", nullable: true),
                NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                FailedAttempts = table.Column<int>(type: "integer", nullable: false),
                ClaimId = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PendingMessageDeletions", x => x.MessageId);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PendingMessageDeletions_NextAttemptAt_MessageId",
            table: "PendingMessageDeletions",
            columns: new[] { "NextAttemptAt", "MessageId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PendingMessageDeletions");
    }
}
