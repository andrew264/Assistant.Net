using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class TunnelRepository(AssistantDbContext context) : ITunnelRepository
{
    public async Task<List<TunnelEntity>> GetAllAsync() =>
        await context.Tunnels
            .AsNoTracking()
            .Include(t => t.Endpoints)
            .ToListAsync()
            .ConfigureAwait(false);

    public async Task<TunnelEntity?> GetByIdAsync(int tunnelId, bool asNoTracking = true)
    {
        var query = context.Tunnels.Include(t => t.Endpoints).AsQueryable();
        if (asNoTracking) query = query.AsNoTracking();

        return await query
            .FirstOrDefaultAsync(t => t.Id == tunnelId)
            .ConfigureAwait(false);
    }

    public async Task<List<TunnelEntity>> GetByGuildIdAsync(ulong guildId)
    {
        return await context.Tunnels
            .AsNoTracking()
            .Include(t => t.Endpoints)
            .Where(t => t.Endpoints.Any(e => e.GuildId == guildId))
            .OrderBy(t => t.Id)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<List<TunnelEntity>> GetByChannelIdAsync(ulong channelId, bool asNoTracking = true)
    {
        var query = context.Tunnels.Include(t => t.Endpoints).AsQueryable();
        if (asNoTracking) query = query.AsNoTracking();

        return await query
            .Where(t => t.Endpoints.Any(e => e.ChannelId == channelId))
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<bool> EndpointExistsAsync(int tunnelId, ulong channelId)
    {
        return await context.TunnelEndpoints
            .AnyAsync(e => e.TunnelId == tunnelId && e.ChannelId == channelId)
            .ConfigureAwait(false);
    }

    public void Add(TunnelEntity tunnel) => context.Tunnels.Add(tunnel);

    public void Remove(TunnelEntity tunnel) => context.Tunnels.Remove(tunnel);

    public void AddEndpoint(TunnelEndpointEntity endpoint) => context.TunnelEndpoints.Add(endpoint);

    public void RemoveEndpoint(TunnelEndpointEntity endpoint) => context.TunnelEndpoints.Remove(endpoint);

    public void AddMappings(IEnumerable<TunnelMessageMappingEntity> mappings) =>
        context.TunnelMessageMappings.AddRange(mappings);

    public async Task<List<TunnelMessageMappingEntity>> GetRelayedByOriginAsync(int tunnelId, ulong originMessageId)
    {
        return await context.TunnelMessageMappings
            .Where(m => m.TunnelId == tunnelId && m.OriginMessageId == originMessageId && !m.IsOrigin)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<List<TunnelMessageMappingEntity>> GetGroupByOriginAsync(int tunnelId, ulong originMessageId)
    {
        return await context.TunnelMessageMappings
            .Where(m => m.TunnelId == tunnelId && m.OriginMessageId == originMessageId)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<List<TunnelMessageMappingEntity>> GetGroupsByOriginsAsync(int tunnelId,
        IEnumerable<ulong> originMessageIds)
    {
        var ids = originMessageIds.Distinct().ToList();
        if (ids.Count == 0) return [];

        return await context.TunnelMessageMappings
            .Where(m => m.TunnelId == tunnelId && ids.Contains(m.OriginMessageId))
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<List<TunnelMessageMappingEntity>> GetGroupByAnyMessageIdAsync(int tunnelId, ulong messageId)
    {
        var originId = await context.TunnelMessageMappings
            .AsNoTracking()
            .Where(m => m.TunnelId == tunnelId && m.MessageId == messageId)
            .Select(m => (ulong?)m.OriginMessageId)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (!originId.HasValue) return [];

        return await context.TunnelMessageMappings
            .AsNoTracking()
            .Where(m => m.TunnelId == tunnelId && m.OriginMessageId == originId.Value)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public void RemoveMapping(TunnelMessageMappingEntity mapping) =>
        context.TunnelMessageMappings.Remove(mapping);

    public void RemoveMappings(IEnumerable<TunnelMessageMappingEntity> mappings) =>
        context.TunnelMessageMappings.RemoveRange(mappings);

    public async Task<int> DeleteOldMappingsAsync(DateTime cutoffUtc)
    {
        return await context.TunnelMessageMappings
            .Where(m => m.CreatedAt < cutoffUtc)
            .ExecuteDeleteAsync()
            .ConfigureAwait(false);
    }
}