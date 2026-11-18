using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class TunnelRepository(AssistantDbContext context) : ITunnelRepository
{
    public async Task<List<TunnelEntity>> GetAllAsync() =>
        await context.Tunnels
            .AsNoTracking()
            .ToListAsync()
            .ConfigureAwait(false);

    public async Task<TunnelEntity?> GetByIdAsync(int tunnelId, bool asNoTracking = true)
    {
        var query = context.Tunnels.AsQueryable();
        if (asNoTracking) query = query.AsNoTracking();

        return await query
            .FirstOrDefaultAsync(t => t.Id == tunnelId)
            .ConfigureAwait(false);
    }

    public async Task<TunnelEntity?> GetByChannelIdAsync(ulong channelId, bool asNoTracking = true)
    {
        var query = context.Tunnels.AsQueryable();
        if (asNoTracking) query = query.AsNoTracking();

        return await query
            .FirstOrDefaultAsync(t => t.ChannelAId == channelId || t.ChannelBId == channelId)
            .ConfigureAwait(false);
    }

    public async Task<List<TunnelEntity>> GetByGuildIdAsync(ulong guildId)
    {
        return await context.Tunnels
            .AsNoTracking()
            .Where(t => t.GuildAId == guildId || t.GuildBId == guildId)
            .OrderBy(t => t.Id)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<bool> ExistsForAnyChannelAsync(ulong channelAId, ulong channelBId)
    {
        return await context.Tunnels
            .AnyAsync(t =>
                t.ChannelAId == channelAId || t.ChannelBId == channelAId ||
                t.ChannelAId == channelBId || t.ChannelBId == channelBId)
            .ConfigureAwait(false);
    }

    public void Add(TunnelEntity tunnel)
    {
        context.Tunnels.Add(tunnel);
    }

    public void Remove(TunnelEntity tunnel)
    {
        context.Tunnels.Remove(tunnel);
    }

    public void AddMapping(TunnelMessageMappingEntity mapping)
    {
        context.TunnelMessageMappings.Add(mapping);
    }

    public async Task<TunnelMessageMappingEntity?> GetMappingBySourceAsync(int tunnelId, ulong sourceMessageId)
    {
        return await context.TunnelMessageMappings
            .FirstOrDefaultAsync(m => m.TunnelId == tunnelId && m.SourceMessageId == sourceMessageId)
            .ConfigureAwait(false);
    }

    public async Task<TunnelMessageMappingEntity?> GetMappingForReplyAsync(int tunnelId, ulong messageId)
    {
        return await context.TunnelMessageMappings
            .AsNoTracking()
            .FirstOrDefaultAsync(m =>
                m.TunnelId == tunnelId && (m.SourceMessageId == messageId || m.TargetMessageId == messageId))
            .ConfigureAwait(false);
    }

    public async Task<List<TunnelMessageMappingEntity>> GetMappingsBySourceIdsAsync(int tunnelId,
        IEnumerable<ulong> sourceMessageIds)
    {
        var ids = sourceMessageIds.Distinct().ToList();
        if (ids.Count == 0) return [];

        return await context.TunnelMessageMappings
            .Where(m => m.TunnelId == tunnelId && ids.Contains(m.SourceMessageId))
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public void RemoveMapping(TunnelMessageMappingEntity mapping)
    {
        context.TunnelMessageMappings.Remove(mapping);
    }

    public void RemoveMappings(IEnumerable<TunnelMessageMappingEntity> mappings)
    {
        context.TunnelMessageMappings.RemoveRange(mappings);
    }

    public async Task<int> DeleteOldMappingsAsync(DateTime cutoffUtc)
    {
        return await context.TunnelMessageMappings
            .Where(m => m.CreatedAt < cutoffUtc)
            .ExecuteDeleteAsync()
            .ConfigureAwait(false);
    }
}