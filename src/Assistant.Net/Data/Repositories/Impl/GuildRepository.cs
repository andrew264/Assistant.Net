using System.Text.Json;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class GuildRepository(AssistantDbContext context) : IGuildRepository
{
    public async Task<GuildEntity?> GetAsync(ulong guildId, bool asNoTracking = true)
    {
        if (asNoTracking)
            return await context.Guilds.AsNoTracking().FirstOrDefaultAsync(g => g.Id == guildId).ConfigureAwait(false);
        return await context.Guilds.FindAsync(guildId).ConfigureAwait(false);
    }

    public async Task UpsertVolumeAsync(ulong guildId, float volume)
    {
        var clampedVolume = Math.Clamp(volume, 0f, 2f);
        var starboardJson = JsonSerializer.Serialize(new StarboardSettings());
        var loggingJson = JsonSerializer.Serialize(new GuildLoggingSettings());
        await context.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "Guilds" ("Id", "Music_Volume", "Starboard", "Logging")
             VALUES ({guildId}, {clampedVolume}, CAST({starboardJson} AS jsonb), CAST({loggingJson} AS jsonb))
             ON CONFLICT ("Id") DO UPDATE SET "Music_Volume" = EXCLUDED."Music_Volume"
             """).ConfigureAwait(false);
    }

    public async Task UpsertStarboardAsync(ulong guildId, StarboardSettings starboard)
    {
        var starboardJson = JsonSerializer.Serialize(starboard);
        var loggingJson = JsonSerializer.Serialize(new GuildLoggingSettings());
        await context.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "Guilds" ("Id", "Starboard", "Logging")
             VALUES ({guildId}, CAST({starboardJson} AS jsonb), CAST({loggingJson} AS jsonb))
             ON CONFLICT ("Id") DO UPDATE SET "Starboard" = EXCLUDED."Starboard"
             """).ConfigureAwait(false);
    }

    public async Task UpsertLogConfigAsync(ulong guildId, LogType logType, LogChannelConfig config)
    {
        var slot = logType switch
        {
            LogType.Message => nameof(GuildLoggingSettings.Message),
            LogType.User => nameof(GuildLoggingSettings.User),
            LogType.Voice => nameof(GuildLoggingSettings.Voice),
            LogType.Presence => nameof(GuildLoggingSettings.Presence),
            _ => throw new ArgumentOutOfRangeException(nameof(logType), logType, null)
        };

        var starboardJson = JsonSerializer.Serialize(new StarboardSettings());
        var loggingJson = JsonSerializer.Serialize(new GuildLoggingSettings());
        var slotJson = JsonSerializer.Serialize(config);
        await context.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "Guilds" ("Id", "Starboard", "Logging")
             VALUES ({guildId}, CAST({starboardJson} AS jsonb),
                     jsonb_set(CAST({loggingJson} AS jsonb), ARRAY[{slot}], CAST({slotJson} AS jsonb)))
             ON CONFLICT ("Id") DO UPDATE SET "Logging" =
                 jsonb_set("Guilds"."Logging", ARRAY[{slot}], EXCLUDED."Logging" -> {slot})
             """).ConfigureAwait(false);
    }
}