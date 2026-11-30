using Assistant.Net.Data.Entities;
using Assistant.Net.Models.Music;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface IPlaylistRepository
{
    Task<bool> ExistsAsync(ulong userId, ulong guildId, string name);
    Task<int> GetCountAsync(ulong userId, ulong guildId);

    Task<PlaylistEntity?> GetAsync(ulong userId, ulong guildId, string name, bool asNoTracking = true);
    Task<PlaylistEntity?> GetByIdAsync(ulong userId, ulong guildId, long playlistId, bool asNoTracking = true);
    Task<List<PlaylistSummary>> GetSummariesAsync(ulong userId, ulong guildId);
    Task<List<string>> SearchNamesAsync(ulong userId, ulong guildId, string searchTerm, int limit);

    void Add(PlaylistEntity playlist);
    void Remove(PlaylistEntity playlist);

    Task<Dictionary<string, TrackEntity>> GetTracksByUrisAsync(IEnumerable<string> trackUris);
    void AddTrack(TrackEntity track);

    void AddPlaylistItem(PlaylistItemEntity item);
    void RemovePlaylistItem(PlaylistItemEntity item);
}