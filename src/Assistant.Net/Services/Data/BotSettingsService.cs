using System.Collections.Concurrent;
using System.Text.Json;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Data;

public class BotSettingsService(
    IUnitOfWorkFactory uowFactory,
    IMemoryCache memoryCache,
    ILogger<BotSettingsService> logger)
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(6);
    private static readonly StringComparer SubredditComparer = StringComparer.OrdinalIgnoreCase;
    private readonly ConcurrentDictionary<BotSettingKey, SemaphoreSlim> _locks = new();

    public async Task<IReadOnlyList<string>> GetSubredditsAsync(BotSettingKey key)
    {
        if (memoryCache.TryGetValue<IReadOnlyList<string>>(CacheKey(key), out var cached) && cached is not null)
            return cached;

        var gate = GetGate(key);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await LoadSubredditsAsync(key).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<SubredditMutationResult> AddSubredditsAsync(BotSettingKey key, string rawCsv) =>
        UpdateSubredditsAsync(key, rawCsv, true);

    public Task<SubredditMutationResult> RemoveSubredditsAsync(BotSettingKey key, string rawCsv) =>
        UpdateSubredditsAsync(key, rawCsv, false);

    private async Task<SubredditMutationResult> UpdateSubredditsAsync(BotSettingKey key, string rawCsv, bool add)
    {
        var (names, invalidCount) = ParseSubredditCsv(rawCsv);
        var gate = GetGate(key);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = await LoadSubredditsAsync(key).ConfigureAwait(false);
            var requested = names.ToHashSet(SubredditComparer);
            var existing = current.ToHashSet(SubredditComparer);
            var changedCount = add ? names.Count(name => !existing.Contains(name)) : names.Count(existing.Contains);
            if (changedCount == 0)
                return new SubredditMutationResult(0, names.Count, current.Count, invalidCount);

            var updated = add
                ? current.Concat(names.Where(name => !existing.Contains(name))).ToList()
                : current.Where(name => !requested.Contains(name)).ToList();

            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
            await uow.BotSettings.UpsertRawAsync(key, JsonSerializer.Serialize(updated)).ConfigureAwait(false);
            await uow.SaveChangesAsync().ConfigureAwait(false);
            CacheSubreddits(key, updated);
            logger.LogInformation("Updated {BotSettingKey} with {SubredditCount} subreddits", key, updated.Count);
            return new SubredditMutationResult(changedCount, names.Count - changedCount, updated.Count, invalidCount);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<IReadOnlyList<string>> LoadSubredditsAsync(BotSettingKey key)
    {
        if (memoryCache.TryGetValue<IReadOnlyList<string>>(CacheKey(key), out var cached) && cached is not null)
            return cached;

        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var json = await uow.BotSettings.GetRawAsync(key).ConfigureAwait(false);
        var names = json is null ? [] : JsonSerializer.Deserialize<List<string>>(json) ?? [];
        return CacheSubreddits(key, names);
    }

    private static (List<string> Names, int InvalidCount) ParseSubredditCsv(string rawCsv)
    {
        var seen = new HashSet<string>(SubredditComparer);
        var names = new List<string>();
        var invalidCount = 0;
        foreach (var token in rawCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var name = token.TrimStart('/');
            if (name.StartsWith("r/", StringComparison.OrdinalIgnoreCase))
                name = name[2..];
            name = name.Trim('/');

            if (name.Length == 0 || name.Contains('/') || name.Any(char.IsWhiteSpace))
                invalidCount++;
            else if (seen.Add(name))
                names.Add(name);
        }

        return (names, invalidCount);
    }

    private IReadOnlyList<string> CacheSubreddits(BotSettingKey key, List<string> names) =>
        memoryCache.Set(CacheKey(key), names.AsReadOnly(), CacheDuration);

    private SemaphoreSlim GetGate(BotSettingKey key) => _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));

    private static string CacheKey(BotSettingKey key) => $"bot_setting:{key}";
}

public readonly record struct SubredditMutationResult(
    int ChangedCount,
    int UnchangedCount,
    int TotalCount,
    int InvalidCount);