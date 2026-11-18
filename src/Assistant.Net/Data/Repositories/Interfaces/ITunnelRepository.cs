using Assistant.Net.Data.Entities;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface ITunnelRepository
{
    Task<List<TunnelEntity>> GetAllAsync();
    Task<TunnelEntity?> GetByIdAsync(int tunnelId, bool asNoTracking = true);
    Task<TunnelEntity?> GetByChannelIdAsync(ulong channelId, bool asNoTracking = true);
    Task<List<TunnelEntity>> GetByGuildIdAsync(ulong guildId);
    Task<bool> ExistsForAnyChannelAsync(ulong channelAId, ulong channelBId);

    void Add(TunnelEntity tunnel);
    void Remove(TunnelEntity tunnel);

    void AddMapping(TunnelMessageMappingEntity mapping);
    Task<TunnelMessageMappingEntity?> GetMappingBySourceAsync(int tunnelId, ulong sourceMessageId);
    Task<TunnelMessageMappingEntity?> GetMappingForReplyAsync(int tunnelId, ulong messageId);

    Task<List<TunnelMessageMappingEntity>> GetMappingsBySourceIdsAsync(int tunnelId,
        IEnumerable<ulong> sourceMessageIds);

    void RemoveMapping(TunnelMessageMappingEntity mapping);
    void RemoveMappings(IEnumerable<TunnelMessageMappingEntity> mappings);
    Task<int> DeleteOldMappingsAsync(DateTime cutoffUtc);
}