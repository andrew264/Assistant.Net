using Assistant.Net.Data.Entities;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface IDmRelayRepository
{
    Task<ulong?> GetChannelIdAsync(ulong userId);
    Task<ulong?> GetUserIdByChannelIdAsync(ulong channelId);
    Task UpsertChannelAsync(ulong userId, ulong channelId);

    Task<DmRelayMappingEntity?> GetMappingByRelayIdAsync(ulong relayMessageId);
    void AddMapping(DmRelayMappingEntity mapping);
}