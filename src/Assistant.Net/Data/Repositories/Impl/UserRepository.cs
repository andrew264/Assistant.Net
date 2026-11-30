using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class UserRepository(AssistantDbContext context) : IUserRepository
{
    public async Task<UserEntity?> GetAsync(ulong userId) =>
        await context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId)
            .ConfigureAwait(false);

    public async Task UpdateIntroductionAsync(ulong userId, string introduction)
    {
        await context.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "Users" ("Id", "About") VALUES ({userId}, {introduction})
             ON CONFLICT ("Id") DO UPDATE SET "About" = EXCLUDED."About"
             """).ConfigureAwait(false);
    }

    public async Task UpdateLastSeenAsync(ulong userId)
    {
        var now = DateTime.UtcNow;
        await context.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "Users" ("Id", "LastSeen") VALUES ({userId}, {now})
             ON CONFLICT ("Id") DO UPDATE SET "LastSeen" = EXCLUDED."LastSeen"
             """).ConfigureAwait(false);
    }
}