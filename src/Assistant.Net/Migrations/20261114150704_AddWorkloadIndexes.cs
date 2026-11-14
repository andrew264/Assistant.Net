using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Assistant.Net.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkloadIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StarredMessages_GuildId",
                table: "StarredMessages");

            migrationBuilder.DropIndex(
                name: "IX_log_settings_guild_id",
                table: "log_settings");

            migrationBuilder.CreateIndex(
                name: "IX_Tracks_Title",
                table: "Tracks",
                column: "Title")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_StarredMessages_GuildId_OriginalMessageId",
                table: "StarredMessages",
                columns: new[] { "GuildId", "OriginalMessageId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_log_settings_guild_id_log_type",
                table: "log_settings",
                columns: new[] { "guild_id", "log_type" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameStats_GuildId_GameType_Elo",
                table: "GameStats",
                columns: new[] { "GuildId", "GameType", "Elo" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tracks_Title",
                table: "Tracks");

            migrationBuilder.DropIndex(
                name: "IX_StarredMessages_GuildId_OriginalMessageId",
                table: "StarredMessages");

            migrationBuilder.DropIndex(
                name: "IX_log_settings_guild_id_log_type",
                table: "log_settings");

            migrationBuilder.DropIndex(
                name: "IX_GameStats_GuildId_GameType_Elo",
                table: "GameStats");

            migrationBuilder.CreateIndex(
                name: "IX_StarredMessages_GuildId",
                table: "StarredMessages",
                column: "GuildId");

            migrationBuilder.CreateIndex(
                name: "IX_log_settings_guild_id",
                table: "log_settings",
                column: "guild_id");
        }
    }
}
