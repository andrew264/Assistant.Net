using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class BotSettingsRepository(AssistantDbContext context) : IBotSettingsRepository
{
    public Task<string?> GetRawAsync(BotSettingKey key) =>
        context.BotSettings.AsNoTracking()
            .Where(setting => setting.Key == key)
            .Select(setting => setting.Value)
            .SingleOrDefaultAsync();

    public async Task UpsertRawAsync(BotSettingKey key, string jsonValue)
    {
        var setting = await context.BotSettings.FindAsync(key).ConfigureAwait(false);
        if (setting is null)
            context.BotSettings.Add(new BotSettingsEntity { Key = key, Value = jsonValue });
        else
            setting.Value = jsonValue;
    }
}