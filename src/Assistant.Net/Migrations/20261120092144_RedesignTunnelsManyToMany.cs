using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Assistant.Net.Migrations
{
    /// <inheritdoc />
    public partial class RedesignTunnelsManyToMany : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Tunnels_Guilds_GuildAId",
                table: "Tunnels");

            migrationBuilder.DropForeignKey(
                name: "FK_Tunnels_Guilds_GuildBId",
                table: "Tunnels");

            migrationBuilder.DropIndex(
                name: "IX_Tunnels_ChannelAId",
                table: "Tunnels");

            migrationBuilder.DropIndex(
                name: "IX_Tunnels_ChannelBId",
                table: "Tunnels");

            migrationBuilder.DropIndex(
                name: "IX_Tunnels_GuildAId",
                table: "Tunnels");

            migrationBuilder.DropIndex(
                name: "IX_Tunnels_GuildBId",
                table: "Tunnels");

            migrationBuilder.DropIndex(
                name: "IX_TunnelMessageMappings_TargetMessageId",
                table: "TunnelMessageMappings");

            migrationBuilder.DropIndex(
                name: "IX_TunnelMessageMappings_TunnelId_SourceMessageId",
                table: "TunnelMessageMappings");

            migrationBuilder.DropColumn(
                name: "ChannelAId",
                table: "Tunnels");

            migrationBuilder.DropColumn(
                name: "ChannelBId",
                table: "Tunnels");

            migrationBuilder.DropColumn(
                name: "Direction",
                table: "Tunnels");

            migrationBuilder.DropColumn(
                name: "GuildAId",
                table: "Tunnels");

            migrationBuilder.DropColumn(
                name: "GuildBId",
                table: "Tunnels");

            migrationBuilder.RenameColumn(
                name: "TargetMessageId",
                table: "TunnelMessageMappings",
                newName: "OriginMessageId");

            migrationBuilder.RenameColumn(
                name: "TargetChannelId",
                table: "TunnelMessageMappings",
                newName: "MessageId");

            migrationBuilder.RenameColumn(
                name: "SourceMessageId",
                table: "TunnelMessageMappings",
                newName: "GuildId");

            migrationBuilder.RenameColumn(
                name: "SourceChannelId",
                table: "TunnelMessageMappings",
                newName: "ChannelId");

            migrationBuilder.AddColumn<string>(
                name: "Name",
                table: "Tunnels",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsOrigin",
                table: "TunnelMessageMappings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "TunnelEndpoints",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TunnelId = table.Column<int>(type: "integer", nullable: false),
                    GuildId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    ChannelId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    ParentChannelId = table.Column<decimal>(type: "numeric(20,0)", nullable: true),
                    Mode = table.Column<int>(type: "integer", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    DisabledReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AddedByUserId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                    JoinedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TunnelEndpoints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TunnelEndpoints_Guilds_GuildId",
                        column: x => x.GuildId,
                        principalTable: "Guilds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TunnelEndpoints_Tunnels_TunnelId",
                        column: x => x.TunnelId,
                        principalTable: "Tunnels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TunnelEndpoints_Users_AddedByUserId",
                        column: x => x.AddedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TunnelMessageMappings_TunnelId_MessageId",
                table: "TunnelMessageMappings",
                columns: new[] { "TunnelId", "MessageId" });

            migrationBuilder.CreateIndex(
                name: "IX_TunnelMessageMappings_TunnelId_OriginMessageId",
                table: "TunnelMessageMappings",
                columns: new[] { "TunnelId", "OriginMessageId" });

            migrationBuilder.CreateIndex(
                name: "IX_TunnelEndpoints_AddedByUserId",
                table: "TunnelEndpoints",
                column: "AddedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TunnelEndpoints_ChannelId",
                table: "TunnelEndpoints",
                column: "ChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_TunnelEndpoints_GuildId",
                table: "TunnelEndpoints",
                column: "GuildId");

            migrationBuilder.CreateIndex(
                name: "IX_TunnelEndpoints_TunnelId_ChannelId",
                table: "TunnelEndpoints",
                columns: new[] { "TunnelId", "ChannelId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TunnelEndpoints");

            migrationBuilder.DropIndex(
                name: "IX_TunnelMessageMappings_TunnelId_MessageId",
                table: "TunnelMessageMappings");

            migrationBuilder.DropIndex(
                name: "IX_TunnelMessageMappings_TunnelId_OriginMessageId",
                table: "TunnelMessageMappings");

            migrationBuilder.DropColumn(
                name: "Name",
                table: "Tunnels");

            migrationBuilder.DropColumn(
                name: "IsOrigin",
                table: "TunnelMessageMappings");

            migrationBuilder.RenameColumn(
                name: "OriginMessageId",
                table: "TunnelMessageMappings",
                newName: "TargetMessageId");

            migrationBuilder.RenameColumn(
                name: "MessageId",
                table: "TunnelMessageMappings",
                newName: "TargetChannelId");

            migrationBuilder.RenameColumn(
                name: "GuildId",
                table: "TunnelMessageMappings",
                newName: "SourceMessageId");

            migrationBuilder.RenameColumn(
                name: "ChannelId",
                table: "TunnelMessageMappings",
                newName: "SourceChannelId");

            migrationBuilder.AddColumn<decimal>(
                name: "ChannelAId",
                table: "Tunnels",
                type: "numeric(20,0)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ChannelBId",
                table: "Tunnels",
                type: "numeric(20,0)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "Direction",
                table: "Tunnels",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "GuildAId",
                table: "Tunnels",
                type: "numeric(20,0)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "GuildBId",
                table: "Tunnels",
                type: "numeric(20,0)",
                nullable: false,
                defaultValue: 0m);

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
                name: "IX_Tunnels_GuildAId",
                table: "Tunnels",
                column: "GuildAId");

            migrationBuilder.CreateIndex(
                name: "IX_Tunnels_GuildBId",
                table: "Tunnels",
                column: "GuildBId");

            migrationBuilder.CreateIndex(
                name: "IX_TunnelMessageMappings_TargetMessageId",
                table: "TunnelMessageMappings",
                column: "TargetMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_TunnelMessageMappings_TunnelId_SourceMessageId",
                table: "TunnelMessageMappings",
                columns: new[] { "TunnelId", "SourceMessageId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Tunnels_Guilds_GuildAId",
                table: "Tunnels",
                column: "GuildAId",
                principalTable: "Guilds",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Tunnels_Guilds_GuildBId",
                table: "Tunnels",
                column: "GuildBId",
                principalTable: "Guilds",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
