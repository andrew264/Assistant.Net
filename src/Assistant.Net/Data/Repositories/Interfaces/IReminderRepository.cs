using Assistant.Net.Data.Entities;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface IReminderRepository
{
    Task<List<(int Id, DateTime TriggerTime)>> GetActiveReminderScheduleAsync();
    Task<List<ReminderEntity>> GetUserRemindersAsync(ulong userId);
    Task<ReminderEntity?> GetAsync(ulong userId, int reminderId);
    Task<ReminderEntity?> GetByIdAsync(int reminderId);

    void Add(ReminderEntity reminder);
    void Remove(ReminderEntity reminder);
}