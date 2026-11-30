using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class ReminderRepository(AssistantDbContext context) : IReminderRepository
{
    public async Task<List<(int Id, DateTime TriggerTime)>> GetActiveReminderScheduleAsync()
    {
        var rows = await context.Reminders
            .AsNoTracking()
            .Select(r => new { r.Id, r.Schedule.TriggerTime })
            .ToListAsync()
            .ConfigureAwait(false);

        return rows.Select(r => (r.Id, r.TriggerTime)).ToList();
    }

    public async Task<List<ReminderEntity>> GetUserRemindersAsync(ulong userId)
    {
        return await context.Reminders
            .AsNoTracking()
            .IgnoreQueryFilters(["ActiveOnly"])
            .Where(r => r.CreatorId == userId || r.TargetUserId == userId)
            .OrderBy(r => r.Schedule.TriggerTime)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<ReminderEntity?> GetAsync(ulong userId, int reminderId)
    {
        return await context.Reminders
            .IgnoreQueryFilters(["ActiveOnly"])
            .FirstOrDefaultAsync(r => r.Id == reminderId && (r.CreatorId == userId || r.TargetUserId == userId))
            .ConfigureAwait(false);
    }

    public async Task<ReminderEntity?> GetByIdAsync(int reminderId)
    {
        return await context.Reminders
            .IgnoreQueryFilters(["ActiveOnly"])
            .FirstOrDefaultAsync(r => r.Id == reminderId)
            .ConfigureAwait(false);
    }

    public void Add(ReminderEntity reminder)
    {
        context.Reminders.Add(reminder);
    }

    public void Remove(ReminderEntity reminder)
    {
        context.Reminders.Remove(reminder);
    }
}