using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Assistant.Net.Migrations
{
    /// <inheritdoc />
    public partial class AddTunnels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Tunnels",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ChannelAId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    GuildAId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    ChannelBId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    GuildBId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    Direction = table.Column<int>(type: "integer", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    SyncBotMessages = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedByUserId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tunnels", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Tunnels_Guilds_GuildAId",
                        column: x => x.GuildAId,
                        principalTable: "Guilds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Tunnels_Guilds_GuildBId",
                        column: x => x.GuildBId,
                        principalTable: "Guilds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Tunnels_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TunnelMessageMappings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TunnelId = table.Column<int>(type: "integer", nullable: false),
                    SourceChannelId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    SourceMessageId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    TargetChannelId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    TargetMessageId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TunnelMessageMappings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TunnelMessageMappings_Tunnels_TunnelId",
                        column: x => x.TunnelId,
                        principalTable: "Tunnels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TunnelMessageMappings_CreatedAt",
                table: "TunnelMessageMappings",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_TunnelMessageMappings_TargetMessageId",
                table: "TunnelMessageMappings",
                column: "TargetMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_TunnelMessageMappings_TunnelId_SourceMessageId",
                table: "TunnelMessageMappings",
                columns: new[] { "TunnelId", "SourceMessageId" });

            migrationBuilder.CreateIndex(
                name: "IX_Tunnels_ChannelAId",
                table: "Tunnels",
                column: "ChannelAId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tunnels_ChannelBId",
                table: "Tunnels",
                column: "ChannelBId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tunnels_CreatedByUserId",
                table: "Tunnels",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Tunnels_GuildAId",
                table: "Tunnels",
                column: "GuildAId");

            migrationBuilder.CreateIndex(
                name: "IX_Tunnels_GuildBId",
                table: "Tunnels",
                column: "GuildBId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TunnelMessageMappings");

            migrationBuilder.DropTable(
                name: "Tunnels");
        }
    }
}
