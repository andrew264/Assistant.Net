using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface IGameStatsRepository
{
    Task<List<GameStatEntity>> GetUserGuildStatsAsync(ulong userId, ulong guildId);

    Task<Dictionary<ulong, GameStatEntity>> GetOrCreateStatsAsync(ulong guildId, GameType gameType,
        IEnumerable<ulong> userIds);

    Task<List<GameStatEntity>> GetLeaderboardAsync(ulong guildId, GameType gameType, int limit);
}