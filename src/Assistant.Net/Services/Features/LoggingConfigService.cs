using System.Collections.Concurrent;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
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
    private readonly ConcurrentDictionary<ulong, SemaphoreSlim> _locks = new();

    public async Task<GuildLoggingSettings> GetAllLogConfigsAsync(ulong guildId)
    {
        var cacheKey = $"{CachePrefix}{guildId}";
        if (memoryCache.TryGetValue(cacheKey, out GuildLoggingSettings? cached) && cached != null) return cached;
        var gate = _locks.GetOrAdd(guildId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (memoryCache.TryGetValue(cacheKey, out cached) && cached != null) return cached;
            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
            var guild = await uow.Guilds.GetAsync(guildId).ConfigureAwait(false);
            var settings = guild?.Logging ?? new GuildLoggingSettings();
            memoryCache.Set(cacheKey, settings, CacheDuration);
            return settings;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<LogChannelConfig> GetLogConfigAsync(ulong guildId, LogType logType) =>
        (await GetAllLogConfigsAsync(guildId).ConfigureAwait(false)).Get(logType);

    public async Task UpdateLogConfigAsync(ulong guildId, LogType logType, LogChannelConfig updated)
    {
        var gate = _locks.GetOrAdd(guildId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
            var guild = await uow.Guilds.GetAsync(guildId).ConfigureAwait(false);
            var logging = guild?.Logging ?? new GuildLoggingSettings();
            var slot = logging.Get(logType);
            slot.IsEnabled = updated.IsEnabled;
            slot.ChannelId = updated.ChannelId;
            slot.DeleteDelayMs = updated.DeleteDelayMs;
            slot.UpdatedAt = DateTime.UtcNow;
            var changed = await uow.Guilds.ExecuteUpdateLoggingAsync(guildId, logging).ConfigureAwait(false);
            if (changed == 0)
            {
                uow.Guilds.Add(new GuildEntity { Id = guildId, Logging = logging });
                await uow.SaveChangesAsync().ConfigureAwait(false);
            }

            memoryCache.Set($"{CachePrefix}{guildId}", logging, CacheDuration);
            logger.LogInformation("Updated log config for Guild {GuildId}, Type {LogType}", guildId, logType);
        }
        finally
        {
            gate.Release();
        }
    }
}