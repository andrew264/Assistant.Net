using Assistant.Net.Data;
using Assistant.Net.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Assistant.Net.Services.Data;

public class MessageCleanupQueue(IDbContextFactory<AssistantDbContext> dbFactory, ILogger<MessageCleanupQueue> logger)
{
    private static readonly TimeSpan ClaimDuration = TimeSpan.FromMinutes(2);

    public async Task ScheduleAsync(ulong channelId, ulong messageId, int delayMs, ulong? webhookId = null)
    {
        if (delayMs <= 0) return;

        var deletion = new PendingMessageDeletion
        {
            ChannelId = channelId,
            MessageId = messageId,
            WebhookId = webhookId,
            NextAttemptAt = DateTime.UtcNow.AddMilliseconds(delayMs)
        };

        try
        {
            await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
            db.PendingMessageDeletions.Add(deletion);
            await db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.UniqueViolation
                                           })
        {
            // A job for this message is already scheduled.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to schedule deletion of message {MessageId} in channel {ChannelId}.",
                messageId, channelId);
        }
    }

    internal async Task<List<PendingMessageDeletion>> GetDueAsync(int limit, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.PendingMessageDeletions.AsNoTracking()
            .Where(job => job.NextAttemptAt <= now)
            .OrderBy(job => job.NextAttemptAt).ThenBy(job => job.MessageId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task<Guid?> TryClaimAsync(PendingMessageDeletion job, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var claimId = Guid.NewGuid();
        var claimExpiresAt = now + ClaimDuration;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var updated = await db.PendingMessageDeletions
            .Where(row => row.MessageId == job.MessageId && row.NextAttemptAt <= now &&
                          row.ClaimId == job.ClaimId && row.FailedAttempts == job.FailedAttempts)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.ClaimId, claimId)
                .SetProperty(row => row.NextAttemptAt, claimExpiresAt), cancellationToken).ConfigureAwait(false);
        return updated == 1 ? claimId : null;
    }

    internal async Task CompleteAsync(ulong messageId, Guid claimId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.PendingMessageDeletions.Where(job => job.MessageId == messageId && job.ClaimId == claimId)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task RetryAsync(ulong messageId, Guid claimId, TimeSpan delay, CancellationToken cancellationToken)
    {
        var nextAttemptAt = DateTime.UtcNow + delay;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.PendingMessageDeletions.Where(job => job.MessageId == messageId && job.ClaimId == claimId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.FailedAttempts, job => job.FailedAttempts + 1)
                .SetProperty(job => job.ClaimId, (Guid?)null)
                .SetProperty(job => job.NextAttemptAt, nextAttemptAt), cancellationToken).ConfigureAwait(false);
    }
}