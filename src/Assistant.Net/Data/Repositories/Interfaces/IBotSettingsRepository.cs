using Assistant.Net.Data.Enums;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface IBotSettingsRepository
{
    Task<string?> GetRawAsync(BotSettingKey key);
    Task UpsertRawAsync(BotSettingKey key, string jsonValue);
}