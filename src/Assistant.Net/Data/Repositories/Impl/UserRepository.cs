using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Repositories.Impl;

public class UserRepository(AssistantDbContext context) : IUserRepository
{
    public async Task EnsureExistsAsync(ulong userId)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO \"Users\" (\"Id\") VALUES ({userId}) ON CONFLICT (\"Id\") DO NOTHING")
            .ConfigureAwait(false);
    }

    public async Task EnsureUsersExistAsync(IEnumerable<ulong> userIds)
    {
        var distinctIds = userIds.Distinct().ToList();

        var existingIds = await context.Users
            .Where(u => distinctIds.Contains(u.Id))
            .Select(u => u.Id)
            .ToListAsync()
            .ConfigureAwait(false);

        var missingIds = distinctIds.Except(existingIds).ToList();

        if (missingIds.Count > 0) context.Users.AddRange(missingIds.Select(id => new UserEntity { Id = id }));
    }

    public async Task<UserEntity?> GetAsync(ulong userId) =>
        await context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId)
            .ConfigureAwait(false);

    public async Task UpdateIntroductionAsync(ulong userId, string introduction)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
             INSERT INTO "Users" ("Id", "About") VALUES ({userId}, {introduction})
             ON CONFLICT ("Id") DO UPDATE SET "About" = EXCLUDED."About"
             """).ConfigureAwait(false);
    }

    public async Task UpdateLastSeenAsync(ulong userId)
    {
        var now = DateTime.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
             INSERT INTO "Users" ("Id", "LastSeen") VALUES ({userId}, {now})
             ON CONFLICT ("Id") DO UPDATE SET "LastSeen" = EXCLUDED."LastSeen"
             """).ConfigureAwait(false);
    }
}