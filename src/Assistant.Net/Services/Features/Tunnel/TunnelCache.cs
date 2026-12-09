using System.Collections.Concurrent;
using System.Collections.Immutable;
using Assistant.Net.Data.Entities;

namespace Assistant.Net.Services.Features.Tunnel;

internal sealed class TunnelCache
{
    private readonly Lock _cacheLock = new();
    private readonly ConcurrentDictionary<ulong, ImmutableArray<int>> _channelToTunnelIds = new();
    private readonly ConcurrentDictionary<int, TunnelEntity> _tunnelsById = new();

    internal void ReplaceAll(IEnumerable<TunnelEntity> tunnels)
    {
        lock (_cacheLock)
        {
            _tunnelsById.Clear();
            _channelToTunnelIds.Clear();

            foreach (var tunnel in tunnels)
                CacheTunnelLocked(tunnel);
        }
    }

    internal List<TunnelEntity> GetForChannel(ulong channelId)
    {
        if (!_channelToTunnelIds.TryGetValue(channelId, out var tunnelIds) || tunnelIds.IsDefaultOrEmpty)
            return [];

        List<TunnelEntity> result = new(tunnelIds.Length);
        foreach (var id in tunnelIds)
            if (_tunnelsById.TryGetValue(id, out var tunnel))
                result.Add(tunnel);

        return result;
    }

    internal void Update(TunnelEntity tunnel)
    {
        lock (_cacheLock)
        {
            UncacheTunnelLocked(tunnel.Id);
            CacheTunnelLocked(CloneSnapshot(tunnel));
        }
    }

    internal void Remove(int tunnelId)
    {
        lock (_cacheLock)
        {
            UncacheTunnelLocked(tunnelId);
        }
    }

    private void CacheTunnelLocked(TunnelEntity tunnel)
    {
        _tunnelsById[tunnel.Id] = tunnel;
        foreach (var endpoint in tunnel.Endpoints)
            _channelToTunnelIds.AddOrUpdate(
                endpoint.ChannelId,
                [tunnel.Id],
                (_, existing) => existing.Contains(tunnel.Id) ? existing : existing.Add(tunnel.Id));
    }

    private void UncacheTunnelLocked(int tunnelId)
    {
        if (!_tunnelsById.TryRemove(tunnelId, out var existing)) return;

        foreach (var endpoint in existing.Endpoints)
        {
            if (!_channelToTunnelIds.TryGetValue(endpoint.ChannelId, out var ids)) continue;
            var updated = ids.Remove(tunnelId);
            if (updated.IsEmpty)
                _channelToTunnelIds.TryRemove(endpoint.ChannelId, out _);
            else
                _channelToTunnelIds[endpoint.ChannelId] = updated;
        }
    }

    internal static TunnelEntity CloneSnapshot(TunnelEntity source) =>
        new()
        {
            Id = source.Id,
            Name = source.Name,
            IsEnabled = source.IsEnabled,
            SyncBotMessages = source.SyncBotMessages,
            CreatedByUserId = source.CreatedByUserId,
            CreatedAt = source.CreatedAt,
            Endpoints = source.Endpoints.Select(e => new TunnelEndpoint
            {
                GuildId = e.GuildId,
                ChannelId = e.ChannelId,
                ParentChannelId = e.ParentChannelId,
                Mode = e.Mode,
                IsEnabled = e.IsEnabled,
                DisabledReason = e.DisabledReason,
                AddedByUserId = e.AddedByUserId,
                JoinedAt = e.JoinedAt
            }).ToList()
        };
}