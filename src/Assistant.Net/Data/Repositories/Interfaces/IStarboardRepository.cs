using Assistant.Net.Data.Entities;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface IStarboardRepository
{
    Task<StarredMessageEntity?> GetStarredMessageAsync(ulong guildId, ulong originalMessageId);

    Task<List<StarredMessageEntity>> GetStarredMessagesByOriginalIdsAsync(ulong guildId,
        IEnumerable<ulong> originalMessageIds);

    void AddStarredMessage(StarredMessageEntity message);
    void RemoveStarredMessage(StarredMessageEntity message);
    void RemoveStarredMessages(IEnumerable<StarredMessageEntity> messages);
}