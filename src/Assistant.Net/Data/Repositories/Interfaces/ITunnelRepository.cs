using Assistant.Net.Data.Entities;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface ITunnelRepository
{
    Task<List<TunnelEntity>> GetAllAsync();
    Task<TunnelEntity?> GetByIdAsync(int tunnelId, bool asNoTracking = true);
    Task<List<TunnelEntity>> GetByGuildIdAsync(ulong guildId);
    Task<List<TunnelEntity>> GetByChannelIdAsync(ulong channelId, bool asNoTracking = true);
    Task<bool> EndpointExistsAsync(int tunnelId, ulong channelId);

    void Add(TunnelEntity tunnel);
    void Remove(TunnelEntity tunnel);
    void AddEndpoint(TunnelEndpointEntity endpoint);
    void RemoveEndpoint(TunnelEndpointEntity endpoint);

    void AddMappings(IEnumerable<TunnelMessageMappingEntity> mappings);
    Task<List<TunnelMessageMappingEntity>> GetRelayedByOriginAsync(int tunnelId, ulong originMessageId);
    Task<List<TunnelMessageMappingEntity>> GetGroupByOriginAsync(int tunnelId, ulong originMessageId);
    Task<List<TunnelMessageMappingEntity>> GetGroupsByOriginsAsync(int tunnelId, IEnumerable<ulong> originMessageIds);
    Task<List<TunnelMessageMappingEntity>> GetGroupByAnyMessageIdAsync(int tunnelId, ulong messageId);

    void RemoveMapping(TunnelMessageMappingEntity mapping);
    void RemoveMappings(IEnumerable<TunnelMessageMappingEntity> mappings);
    Task<int> DeleteOldMappingsAsync(DateTime cutoffUtc);
}