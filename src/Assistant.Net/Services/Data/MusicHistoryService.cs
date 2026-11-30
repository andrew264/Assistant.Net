using System.Collections.Concurrent;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Models.Music;
using Assistant.Net.Options;
using Lavalink4NET.Players;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Assistant.Net.Services.Data;

public class MusicHistoryService
{
    private const string SettingsCachePrefix = "music:settings:";
    private static readonly TimeSpan SettingsCacheDuration = TimeSpan.FromHours(2);
    private readonly ILogger<MusicHistoryService> _logger;
    private readonly IMemoryCache _memoryCache;
    private readonly MusicOptions _musicOptions;
    private readonly ConcurrentDictionary<ulong, SemaphoreSlim> _settingsLocks = new();

    private readonly IUnitOfWorkFactory _uowFactory;

    public MusicHistoryService(
        IUnitOfWorkFactory uowFactory,
        ILogger<MusicHistoryService> logger,
        IOptions<MusicOptions> musicOptions,
        IMemoryCache memoryCache)
    {
        _uowFactory = uowFactory;
        _logger = logger;
        _musicOptions = musicOptions.Value;
        _memoryCache = memoryCache;

        _logger.LogInformation("MusicHistoryService initialized.");
    }

    public async Task AddSongToHistoryAsync(ulong guildId, ITrackQueueItem queueItem)
    {
        if (queueItem.Track?.Uri is null)
        {
            _logger.LogWarning("Cannot add track to history: Track or URI is null. Guild: {GuildId}", guildId);
            return;
        }

        var requesterId = 0UL;
        var customQueueItem = queueItem.As<CustomTrackQueueItem>();
        if (customQueueItem is not null)
            requesterId = customQueueItem.RequesterId;
        else
            _logger.LogWarning(
                "Could not determine requester for track '{TrackTitle}' in guild {GuildId}. The queue item was not a CustomTrackQueueItem.",
                queueItem.Track.Title, guildId);

        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        try
        {
            var trackUri = queueItem.Track.Uri.ToString();
            var track = await uow.Music.GetTrackByUriAsync(trackUri).ConfigureAwait(false);
            if (track == null)
            {
                track = new TrackEntity
                {
                    Uri = trackUri,
                    Title = queueItem.Track.Title,
                    Artist = queueItem.Track.Author,
                    ThumbnailUrl = queueItem.Track.ArtworkUri?.ToString(),
                    Duration = queueItem.Track.Duration.TotalSeconds,
                    Source = queueItem.Track.SourceName ?? "unknown"
                };
                uow.Music.AddTrack(track);
            }

            var playHistory = new PlayHistoryEntity
            {
                GuildId = guildId,
                Track = track,
                RequestedBy = requesterId,
                PlayedAt = DateTime.UtcNow
            };
            uow.Music.AddPlayHistory(playHistory);

            await uow.SaveChangesAsync().ConfigureAwait(false);
            _logger.LogDebug("Added song '{SongTitle}' to history for Guild {GuildId}.", queueItem.Track.Title,
                guildId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add song to history for Guild {GuildId}.", guildId);
        }
    }

    public async Task<List<TrackPlayCount>> GetTopPlaysAsync(ulong guildId, ulong? requesterId = null, int limit = 10)
    {
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);
        var result = await uow.Music.GetTopPlaysAsync(guildId, requesterId, limit).ConfigureAwait(false);
        return result.Select(x => new TrackPlayCount(x.Track, x.Count)).ToList();
    }

    public async Task<IEnumerable<TrackEntity>> SearchSongHistoryAsync(string searchTerm)
    {
        if (string.IsNullOrWhiteSpace(searchTerm)) return [];
        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.Music.SearchTracksAsync(searchTerm, _musicOptions.TitleSimilarityCutoff, 24)
            .ConfigureAwait(false);
    }

    public async Task<float> GetGuildVolumeAsync(ulong guildId)
    {
        var cacheKey = $"{SettingsCachePrefix}{guildId}";
        if (_memoryCache.TryGetValue(cacheKey, out float cachedVolume)) return cachedVolume;
        var guildLock = _settingsLocks.GetOrAdd(guildId, _ => new SemaphoreSlim(1, 1));
        await guildLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_memoryCache.TryGetValue(cacheKey, out cachedVolume)) return cachedVolume;
            await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);
            var guild = await uow.Guilds.GetAsync(guildId).ConfigureAwait(false);
            var volume = guild?.Music.Volume ?? _musicOptions.DefaultVolume;
            _memoryCache.Set(cacheKey, volume, SettingsCacheDuration);
            return volume;
        }
        finally
        {
            guildLock.Release();
        }
    }

    public async Task SetGuildVolumeAsync(ulong guildId, double volume)
    {
        var clampedVolume = (float)Math.Clamp(volume, 0.0, 2.0);
        var cacheKey = $"{SettingsCachePrefix}{guildId}";

        await using var uow = await _uowFactory.CreateAsync().ConfigureAwait(false);

        try
        {
            var affected = await uow.Guilds.ExecuteUpdateVolumeAsync(guildId, clampedVolume).ConfigureAwait(false);
            if (affected == 0)
            {
                uow.Guilds.Add(new GuildEntity
                    { Id = guildId, Music = new GuildMusicSettings { Volume = clampedVolume } });
                await uow.SaveChangesAsync().ConfigureAwait(false);
            }

            _logger.LogInformation("Set volume for Guild {GuildId} to {Volume}%.", guildId, clampedVolume * 100);
            _memoryCache.Set(cacheKey, clampedVolume, SettingsCacheDuration);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set volume for Guild {GuildId}.", guildId);
        }
    }
}