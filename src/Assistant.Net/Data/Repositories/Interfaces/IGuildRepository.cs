using Assistant.Net.Data.Entities;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface IGuildRepository
{
    Task<GuildEntity?> GetAsync(ulong guildId, bool asNoTracking = true);
    void Add(GuildEntity guild);
    Task<int> ExecuteUpdateVolumeAsync(ulong guildId, float volume);
    Task<int> ExecuteUpdateStarboardAsync(ulong guildId, StarboardSettings starboard);
    Task<int> ExecuteUpdateLoggingAsync(ulong guildId, GuildLoggingSettings logging);
}