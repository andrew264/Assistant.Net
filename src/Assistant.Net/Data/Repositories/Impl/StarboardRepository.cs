using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class StarboardRepository(AssistantDbContext context) : IStarboardRepository
{
    public async Task<StarredMessageEntity?> GetStarredMessageAsync(ulong guildId, ulong originalMessageId)
    {
        return await context.StarredMessages
            .FirstOrDefaultAsync(sm => sm.GuildId == guildId && sm.OriginalMessageId == originalMessageId)
            .ConfigureAwait(false);
    }

    public async Task<List<StarredMessageEntity>> GetStarredMessagesByOriginalIdsAsync(ulong guildId,
        IEnumerable<ulong> originalMessageIds)
    {
        return await context.StarredMessages
            .Where(sm => sm.GuildId == guildId && originalMessageIds.Contains(sm.OriginalMessageId))
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public void AddStarredMessage(StarredMessageEntity message)
    {
        context.StarredMessages.Add(message);
    }

    public void RemoveStarredMessage(StarredMessageEntity message)
    {
        context.StarredMessages.Remove(message);
    }

    public void RemoveStarredMessages(IEnumerable<StarredMessageEntity> messages)
    {
        context.StarredMessages.RemoveRange(messages);
    }
}