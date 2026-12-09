using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface IGuildRepository
{
    Task<GuildEntity?> GetAsync(ulong guildId, bool asNoTracking = true);
    Task UpsertVolumeAsync(ulong guildId, float volume);
    Task UpsertStarboardAsync(ulong guildId, StarboardSettings starboard);
    Task UpsertLogConfigAsync(ulong guildId, LogType logType, LogChannelConfig config);
}