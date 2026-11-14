using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class PlaylistRepository(AssistantDbContext context) : IPlaylistRepository
{
    public async Task<bool> ExistsAsync(ulong userId, ulong guildId, string name)
    {
        return await context.Playlists.AnyAsync(p => p.UserId == userId && p.GuildId == guildId && p.Name == name)
            .ConfigureAwait(false);
    }

    public async Task<int> GetCountAsync(ulong userId, ulong guildId)
    {
        return await context.Playlists.CountAsync(p => p.UserId == userId && p.GuildId == guildId)
            .ConfigureAwait(false);
    }

    public async Task<PlaylistEntity?> GetAsync(ulong userId, ulong guildId, string name, bool asNoTracking = true)
    {
        var query = context.Playlists.AsQueryable();
        if (asNoTracking) query = query.AsNoTracking();

        return await query
            .Include(p => p.Items)
            .ThenInclude(i => i.Track)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.UserId == userId && p.GuildId == guildId && p.Name == name)
            .ConfigureAwait(false);
    }

    public async Task<PlaylistEntity?> GetByIdAsync(ulong userId, ulong guildId, long playlistId,
        bool asNoTracking = true)
    {
        var query = context.Playlists.AsQueryable();
        if (asNoTracking) query = query.AsNoTracking();

        return await query
            .Include(p => p.Items)
            .ThenInclude(i => i.Track)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.UserId == userId && p.GuildId == guildId && p.Id == playlistId)
            .ConfigureAwait(false);
    }

    public async Task<List<PlaylistEntity>> GetAllAsync(ulong userId, ulong guildId)
    {
        return await context.Playlists
            .AsNoTracking()
            .Where(p => p.UserId == userId && p.GuildId == guildId)
            .OrderBy(p => p.Name)
            .Include(p => p.Items)
            .AsSplitQuery()
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<List<string>> SearchNamesAsync(ulong userId, ulong guildId, string searchTerm, int limit)
    {
        var query = context.Playlists
            .AsNoTracking()
            .Where(p => p.UserId == userId && p.GuildId == guildId);

        if (!string.IsNullOrWhiteSpace(searchTerm))
            query = query.Where(p => EF.Functions.ILike(p.Name, $"%{searchTerm}%"));

        return await query
            .OrderBy(p => p.Name)
            .Select(p => p.Name)
            .Take(limit)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public void Add(PlaylistEntity playlist)
    {
        context.Playlists.Add(playlist);
    }

    public void Remove(PlaylistEntity playlist)
    {
        context.Playlists.Remove(playlist);
    }

    public async Task<TrackEntity?> GetTrackByUriAsync(string trackUri)
    {
        return await context.Tracks.FirstOrDefaultAsync(t => t.Uri == trackUri).ConfigureAwait(false);
    }

    public async Task<Dictionary<string, TrackEntity>> GetTracksByUrisAsync(IEnumerable<string> trackUris)
    {
        var distinctUris = trackUris.Distinct().ToList();
        if (distinctUris.Count == 0) return [];

        return await context.Tracks
            .Where(t => distinctUris.Contains(t.Uri))
            .ToDictionaryAsync(t => t.Uri)
            .ConfigureAwait(false);
    }

    public void AddTrack(TrackEntity track)
    {
        context.Tracks.Add(track);
    }

    public void AddPlaylistItem(PlaylistItemEntity item)
    {
        context.PlaylistItems.Add(item);
    }

    public void RemovePlaylistItem(PlaylistItemEntity item)
    {
        context.PlaylistItems.Remove(item);
    }
}