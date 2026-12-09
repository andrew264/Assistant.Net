using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Utilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features;

public class LoggingConfigService(
    IUnitOfWorkFactory uowFactory,
    IMemoryCache memoryCache,
    ILogger<LoggingConfigService> logger)
{
    private const string CachePrefix = "log_config:";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);
    private readonly AsyncKeyedLock<ulong> _locks = new();

    public async Task<GuildLoggingSettings> GetAllLogConfigsAsync(ulong guildId)
    {
        var cacheKey = $"{CachePrefix}{guildId}";
        if (memoryCache.TryGetValue(cacheKey, out GuildLoggingSettings? cached) && cached != null) return cached;
        using var gate = await _locks.AcquireAsync(guildId).ConfigureAwait(false);
        if (memoryCache.TryGetValue(cacheKey, out cached) && cached != null) return cached;
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var guild = await uow.Guilds.GetAsync(guildId).ConfigureAwait(false);
        var settings = guild?.Logging ?? new GuildLoggingSettings();
        memoryCache.Set(cacheKey, settings, CacheDuration);
        return settings;
    }

    public async Task<LogChannelConfig> GetLogConfigAsync(ulong guildId, LogType logType) =>
        (await GetAllLogConfigsAsync(guildId).ConfigureAwait(false)).Get(logType);

    public async Task UpdateLogConfigAsync(ulong guildId, LogType logType, LogChannelConfig updated)
    {
        using var gate = await _locks.AcquireAsync(guildId).ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var config = new LogChannelConfig
        {
            IsEnabled = updated.IsEnabled,
            ChannelId = updated.ChannelId,
            DeleteDelayMs = updated.DeleteDelayMs,
            UpdatedAt = DateTime.UtcNow
        };
        await uow.Guilds.UpsertLogConfigAsync(guildId, logType, config).ConfigureAwait(false);

        memoryCache.Remove($"{CachePrefix}{guildId}");
        logger.LogInformation("Updated log config for Guild {GuildId}, Type {LogType}", guildId, logType);
    }
}