using System;
using Assistant.Net.Data.Enums;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Assistant.Net.Migrations;

/// <inheritdoc />
public partial class _20261130125051_InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .Annotation("Npgsql:Enum:game_type", "tic_tac_toe,rps,hand_cricket")
            .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");

        migrationBuilder.CreateTable(
            name: "BotSettings",
            columns: table => new
            {
                Key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Value = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BotSettings", x => x.Key);
            });

        migrationBuilder.CreateTable(
            name: "DmRelayMappings",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                UserId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                OriginalMessageId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                RelayMessageId = table.Column<decimal>(type: "numeric(20,0)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DmRelayMappings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "GameStats",
            columns: table => new
            {
                GuildId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                UserId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                GameType = table.Column<GameType>(type: "game_type", nullable: false),
                Record_Elo = table.Column<double>(type: "double precision", nullable: false),
                Record_Losses = table.Column<int>(type: "integer", nullable: false),
                Record_Ties = table.Column<int>(type: "integer", nullable: false),
                Record_Wins = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GameStats", x => new { x.GuildId, x.UserId, x.GameType });
            });

        migrationBuilder.CreateTable(
            name: "Guilds",
            columns: table => new
            {
                Id = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                Music_Volume = table.Column<float>(type: "real", nullable: true),
                Logging = table.Column<string>(type: "jsonb", nullable: false),
                Starboard = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Guilds", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Playlists",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                UserId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                GuildId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Playlists", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Reminders",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                CreatorId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                TargetUserId = table.Column<decimal>(type: "numeric(20,0)", nullable: true),
                GuildId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                ChannelId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                Message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                IsDm = table.Column<bool>(type: "boolean", nullable: false),
                Schedule_IsActive = table.Column<bool>(type: "boolean", nullable: false),
                Schedule_LastTriggered = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Schedule_Recurrence = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                Schedule_TriggerTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Reminders", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "StarredMessages",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                GuildId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                OriginalChannelId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                OriginalMessageId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                AuthorId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                StarboardMessageId = table.Column<decimal>(type: "numeric(20,0)", nullable: true),
                IsPosted = table.Column<bool>(type: "boolean", nullable: false),
                LastUpdated = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                VoterIds = table.Column<decimal[]>(type: "numeric(20,0)[]", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StarredMessages", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Tracks",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Uri = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                Title = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                Artist = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                ThumbnailUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                Duration = table.Column<double>(type: "double precision", nullable: false),
                Source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Tracks", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Tunnels",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                SyncBotMessages = table.Column<bool>(type: "boolean", nullable: false),
                CreatedByUserId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Endpoints = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Tunnels", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Users",
            columns: table => new
            {
                Id = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                About = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                LastSeen = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                DmRelayChannelId = table.Column<decimal>(type: "numeric(20,0)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Users", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "PlayHistory",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                GuildId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                TrackId = table.Column<long>(type: "bigint", nullable: false),
                RequestedBy = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                PlayedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayHistory", x => x.Id);
                table.ForeignKey(
                    name: "FK_PlayHistory_Tracks_TrackId",
                    column: x => x.TrackId,
                    principalTable: "Tracks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PlaylistItems",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                PlaylistId = table.Column<long>(type: "bigint", nullable: false),
                TrackId = table.Column<long>(type: "bigint", nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlaylistItems", x => x.Id);
                table.ForeignKey(
                    name: "FK_PlaylistItems_Playlists_PlaylistId",
                    column: x => x.PlaylistId,
                    principalTable: "Playlists",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PlaylistItems_Tracks_TrackId",
                    column: x => x.TrackId,
                    principalTable: "Tracks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "TunnelMessageMappings",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TunnelId = table.Column<int>(type: "integer", nullable: false),
                OriginMessageId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                GuildId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                ChannelId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                MessageId = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                IsOrigin = table.Column<bool>(type: "boolean", nullable: false),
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
            name: "IX_DmRelayMappings_RelayMessageId",
            table: "DmRelayMappings",
            column: "RelayMessageId");

        migrationBuilder.CreateIndex(
            name: "IX_GameStats_GuildId_GameType_Record_Elo",
            table: "GameStats",
            columns: new[] { "GuildId", "GameType", "Record_Elo" },
            descending: new[] { false, false, true })
            .Annotation("Npgsql:IndexInclude", new[] { "UserId", "Record_Wins", "Record_Losses", "Record_Ties" });

        migrationBuilder.CreateIndex(
            name: "IX_PlayHistory_GuildId_RequestedBy_TrackId",
            table: "PlayHistory",
            columns: new[] { "GuildId", "RequestedBy", "TrackId" });

        migrationBuilder.CreateIndex(
            name: "IX_PlayHistory_GuildId_TrackId",
            table: "PlayHistory",
            columns: new[] { "GuildId", "TrackId" });

        migrationBuilder.CreateIndex(
            name: "IX_PlayHistory_TrackId",
            table: "PlayHistory",
            column: "TrackId");

        migrationBuilder.CreateIndex(
            name: "IX_PlaylistItems_PlaylistId_Position",
            table: "PlaylistItems",
            columns: new[] { "PlaylistId", "Position" });

        migrationBuilder.CreateIndex(
            name: "IX_PlaylistItems_TrackId",
            table: "PlaylistItems",
            column: "TrackId");

        migrationBuilder.CreateIndex(
            name: "IX_Playlists_UserId_GuildId_Name",
            table: "Playlists",
            columns: new[] { "UserId", "GuildId", "Name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Reminders_CreatorId",
            table: "Reminders",
            column: "CreatorId");

        migrationBuilder.CreateIndex(
            name: "IX_Reminders_Schedule_TriggerTime",
            table: "Reminders",
            column: "Schedule_TriggerTime",
            filter: "\"Schedule_IsActive\" = true")
            .Annotation("Npgsql:IndexInclude", new[] { "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_Reminders_TargetUserId",
            table: "Reminders",
            column: "TargetUserId");

        migrationBuilder.CreateIndex(
            name: "IX_StarredMessages_GuildId_OriginalMessageId",
            table: "StarredMessages",
            columns: new[] { "GuildId", "OriginalMessageId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Tracks_Title",
            table: "Tracks",
            column: "Title")
            .Annotation("Npgsql:IndexMethod", "gin")
            .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

        migrationBuilder.CreateIndex(
            name: "IX_Tracks_Uri",
            table: "Tracks",
            column: "Uri",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_TunnelMessageMappings_CreatedAt",
            table: "TunnelMessageMappings",
            column: "CreatedAt");

        migrationBuilder.CreateIndex(
            name: "IX_TunnelMessageMappings_TunnelId_MessageId",
            table: "TunnelMessageMappings",
            columns: new[] { "TunnelId", "MessageId" });

        migrationBuilder.CreateIndex(
            name: "IX_TunnelMessageMappings_TunnelId_OriginMessageId",
            table: "TunnelMessageMappings",
            columns: new[] { "TunnelId", "OriginMessageId" });

        migrationBuilder.CreateIndex(
            name: "IX_Tunnels_Endpoints",
            table: "Tunnels",
            column: "Endpoints")
            .Annotation("Npgsql:IndexMethod", "gin")
            .Annotation("Npgsql:IndexOperators", new[] { "jsonb_path_ops" })
            .Annotation("Npgsql:JsonIndexTypes", new[] { "jsonb" });

        migrationBuilder.CreateIndex(
            name: "IX_Users_DmRelayChannelId",
            table: "Users",
            column: "DmRelayChannelId",
            unique: true,
            filter: "\"DmRelayChannelId\" IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BotSettings");

        migrationBuilder.DropTable(
            name: "DmRelayMappings");

        migrationBuilder.DropTable(
            name: "GameStats");

        migrationBuilder.DropTable(
            name: "Guilds");

        migrationBuilder.DropTable(
            name: "PlayHistory");

        migrationBuilder.DropTable(
            name: "PlaylistItems");

        migrationBuilder.DropTable(
            name: "Reminders");

        migrationBuilder.DropTable(
            name: "StarredMessages");

        migrationBuilder.DropTable(
            name: "TunnelMessageMappings");

        migrationBuilder.DropTable(
            name: "Users");

        migrationBuilder.DropTable(
            name: "Playlists");

        migrationBuilder.DropTable(
            name: "Tracks");

        migrationBuilder.DropTable(
            name: "Tunnels");

        migrationBuilder.AlterDatabase()
            .OldAnnotation("Npgsql:Enum:game_type", "tic_tac_toe,rps,hand_cricket")
            .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,");
    }
}
