using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Utilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features;

public class StarboardConfigService(
    IUnitOfWorkFactory uowFactory,
    ILogger<StarboardConfigService> logger) : IDisposable
{
    private const int CacheSizeLimit = 1000;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = CacheSizeLimit });
    private readonly AsyncKeyedLock<ulong> _configLocks = new();

    public void Dispose()
    {
        _cache.Dispose();
        GC.SuppressFinalize(this);
    }

    public async Task<StarboardSettings> GetGuildConfigAsync(ulong guildId)
    {
        if (_cache.TryGetValue(guildId, out StarboardSettings? cached) && cached != null) return cached;

        using var guildLock = await _configLocks.AcquireAsync(guildId).ConfigureAwait(false);
        if (_cache.TryGetValue(guildId, out cached) && cached != null) return cached;

        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var guild = await uow.Guilds.GetAsync(guildId).ConfigureAwait(false);
        var config = guild?.Starboard ?? new StarboardSettings();
        CacheConfig(guildId, config);
        return config;
    }

    public async Task UpdateConfigAsync(ulong guildId, StarboardSettings config)
    {
        using var guildLock = await _configLocks.AcquireAsync(guildId).ConfigureAwait(false);
        config.UpdatedAt = DateTime.UtcNow;
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var affected = await uow.Guilds.ExecuteUpdateStarboardAsync(guildId, config).ConfigureAwait(false);
        if (affected == 0)
        {
            uow.Guilds.Add(new GuildEntity { Id = guildId, Starboard = config });
            await uow.SaveChangesAsync().ConfigureAwait(false);
        }

        CacheConfig(guildId, config);
        logger.LogInformation("Updated starboard config for Guild {GuildId}", guildId);
    }

    private void CacheConfig(ulong guildId, StarboardSettings config) =>
        _cache.Set(guildId, config, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = CacheDuration
        });

    public static bool IsValidEmoji(string emoji)
    {
        if (string.IsNullOrWhiteSpace(emoji)) return false;
        if (char.IsSurrogatePair(emoji, 0) || emoji.Length == 1) return true;
        return RegexPatterns.DiscordEmoji().IsMatch(emoji);
    }
}