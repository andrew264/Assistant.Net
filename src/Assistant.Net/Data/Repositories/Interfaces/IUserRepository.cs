using Assistant.Net.Data.Entities;

namespace Assistant.Net.Data.Repositories.Interfaces;

public interface IUserRepository
{
    Task<UserEntity?> GetAsync(ulong userId);
    Task UpdateIntroductionAsync(ulong userId, string introduction);
    Task UpdateLastSeenAsync(ulong userId);
}