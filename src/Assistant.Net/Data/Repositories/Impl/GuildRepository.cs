using Assistant.Net.Data.Entities;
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

    public void Add(GuildEntity guild) => context.Guilds.Add(guild);

    public Task<int> ExecuteUpdateVolumeAsync(ulong guildId, float volume) => context.Guilds.Where(g => g.Id == guildId)
        .ExecuteUpdateAsync(s => s.SetProperty(g => g.Music.Volume, Math.Clamp(volume, 0f, 2f)));

    public Task<int> ExecuteUpdateStarboardAsync(ulong guildId, StarboardSettings starboard) => context.Guilds
        .Where(g => g.Id == guildId).ExecuteUpdateAsync(s => s.SetProperty(g => g.Starboard, starboard));

    public Task<int> ExecuteUpdateLoggingAsync(ulong guildId, GuildLoggingSettings logging) => context.Guilds
        .Where(g => g.Id == guildId).ExecuteUpdateAsync(s => s.SetProperty(g => g.Logging, logging));
}