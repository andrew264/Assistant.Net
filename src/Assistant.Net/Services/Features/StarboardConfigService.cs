using System.Collections.Concurrent;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Utilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features;

public class StarboardConfigService(
    IUnitOfWorkFactory uowFactory,
    IMemoryCache memoryCache,
    ILogger<StarboardConfigService> logger)
{
    private const string CachePrefix = "starboardConfig:";
    private const int CacheSize = 1000;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);
    private readonly ConcurrentQueue<ulong> _cacheKeysQueue = new();

    public async Task<StarboardSettings> GetGuildConfigAsync(ulong guildId)
    {
        var cacheKey = $"{CachePrefix}{guildId}";
        if (memoryCache.TryGetValue(cacheKey, out StarboardSettings? cached) && cached != null) return cached;
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var guild = await uow.Guilds.GetAsync(guildId).ConfigureAwait(false);
        var config = guild?.Starboard ?? new StarboardSettings();
        AddToCache(guildId, cacheKey, config);
        return config;
    }

    public async Task UpdateConfigAsync(ulong guildId, StarboardSettings config)
    {
        config.UpdatedAt = DateTime.UtcNow;
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var affected = await uow.Guilds.ExecuteUpdateStarboardAsync(guildId, config).ConfigureAwait(false);
        if (affected == 0)
        {
            uow.Guilds.Add(new GuildEntity { Id = guildId, Starboard = config });
            await uow.SaveChangesAsync().ConfigureAwait(false);
        }

        var cacheKey = $"{CachePrefix}{guildId}";
        AddToCache(guildId, cacheKey, config);
        logger.LogInformation("Updated starboard config for Guild {GuildId}", guildId);
    }

    private void AddToCache(ulong guildId, string key, StarboardSettings config)
    {
        memoryCache.Set(key, config, CacheDuration);
        _cacheKeysQueue.Enqueue(guildId);
        while (_cacheKeysQueue.Count > CacheSize && _cacheKeysQueue.TryDequeue(out var oldestGuildId))
            memoryCache.Remove($"{CachePrefix}{oldestGuildId}");
    }

    public static bool IsValidEmoji(string emoji)
    {
        if (string.IsNullOrWhiteSpace(emoji)) return false;
        if (char.IsSurrogatePair(emoji, 0) || emoji.Length == 1) return true;
        return RegexPatterns.DiscordEmoji().IsMatch(emoji);
    }
}