using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class DmRelayRepository(AssistantDbContext context) : IDmRelayRepository
{
    public async Task<ulong?> GetChannelIdAsync(ulong userId) => await context.Users.AsNoTracking()
        .Where(u => u.Id == userId).Select(u => u.DmRelayChannelId).FirstOrDefaultAsync().ConfigureAwait(false);

    public async Task<ulong?> GetUserIdByChannelIdAsync(ulong channelId) => await context.Users.AsNoTracking()
        .Where(u => u.DmRelayChannelId == channelId).Select(u => (ulong?)u.Id).FirstOrDefaultAsync()
        .ConfigureAwait(false);

    public async Task UpsertChannelAsync(ulong userId, ulong channelId)
    {
        await context.Database.ExecuteSqlAsync($"""
                                                INSERT INTO "Users" ("Id", "DmRelayChannelId") VALUES ({userId}, {channelId})
                                                ON CONFLICT ("Id") DO UPDATE SET "DmRelayChannelId" = EXCLUDED."DmRelayChannelId"
                                                """).ConfigureAwait(false);
    }

    public async Task<DmRelayMappingEntity?> GetMappingByRelayIdAsync(ulong relayMessageId)
    {
        return await context.DmRelayMappings
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.RelayMessageId == relayMessageId)
            .ConfigureAwait(false);
    }

    public void AddMapping(DmRelayMappingEntity mapping)
    {
        context.DmRelayMappings.Add(mapping);
    }
}