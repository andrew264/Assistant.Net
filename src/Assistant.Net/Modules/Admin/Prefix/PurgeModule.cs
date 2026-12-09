using System.Net;
using Assistant.Net.Modules.Shared.Attributes;
using Assistant.Net.Options;
using Assistant.Net.Services.Data;
using Discord;
using Discord.Commands;
using Discord.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Assistant.Net.Modules.Admin.Prefix;

public class PurgeModule(
    ILogger<PurgeModule> logger,
    IOptions<DiscordOptions> options,
    MessageCleanupQueue messageCleanup)
    : ModuleBase<SocketCommandContext>
{
    private const int MaxMessagesToFetch = 20_000;

    [Command("purgeuser", RunMode = RunMode.Async)]
    [Alias("yeet")]
    [Summary(
        "Deletes messages based on user ID and/or content keywords. Requires a server administrator or the bot owner.")]
    [RequireUserPermission(GuildPermission.Administrator, Group = "Permission")]
    [RequireBotOwnerCommand(Group = "Permission")]
    [RequireContext(ContextType.Guild)]
    public async Task PurgeUserAsync([Remainder] string? rawArgs = null)
    {
        if (Context.Channel is not ITextChannel textChannel)
        {
            await ReplyAsync("This command can only be used in text channels.").ConfigureAwait(false);
            return;
        }

        try
        {
            await Context.Message.DeleteAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to delete command invocation message for purgeuser.");
        }

        if (string.IsNullOrWhiteSpace(rawArgs))
        {
            await ReplyAsync(
                    $"Usage: `{options.Value.Prefix}purgeuser [userId] [comma,separated,keywords]` or `{options.Value.Prefix}purgeuser [comma,separated,keywords]`")
                .ConfigureAwait(false);
            return;
        }

        var args = rawArgs.Split([' '], StringSplitOptions.RemoveEmptyEntries).ToList();
        ulong? userId = null;

        if (args.Count > 0 && ulong.TryParse(args[0], out var parsedUserId))
        {
            userId = parsedUserId;
            args.RemoveAt(0);
        }

        var contentString = string.Join(" ", args);
        List<string> keywords = [];
        if (!string.IsNullOrWhiteSpace(contentString))
            keywords = contentString.Split(',')
                .Select(s => s.Trim().ToLowerInvariant())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();

        if (!userId.HasValue && keywords.Count == 0)
        {
            await ReplyAsync("Please provide a UserID or comma-separated keywords to search for.")
                .ConfigureAwait(false);
            return;
        }

        logger.LogInformation(
            "[PURGE] Initiated by {User}. Target UserID: {TargetUserId}, Keywords: {KeywordsCount}",
            Context.User, userId?.ToString() ?? "None", keywords.Count);

        var matchingMessages = userId.HasValue && keywords.Count == 0
            ? await SearchUserMessagesAsync(textChannel, userId.Value).ConfigureAwait(false)
            : await ScanChannelMessagesAsync(textChannel, userId, keywords).ConfigureAwait(false);
        var fourteenDaysAgo = DateTimeOffset.UtcNow.AddDays(-14);

        if (matchingMessages.Count == 0)
        {
            var reply = await ReplyAsync("No matching messages found to delete.");
            await messageCleanup.ScheduleAsync(reply.Channel.Id, reply.Id, 30_000).ConfigureAwait(false);
            return;
        }

        var newerMessagesToDelete = matchingMessages.Where(m => m.Timestamp >= fourteenDaysAgo).ToList();
        var olderMessagesToDelete = matchingMessages.Where(m => m.Timestamp < fourteenDaysAgo).ToList();

        var deletedCount = 0;
        try
        {
            if (newerMessagesToDelete.Count > 0)
            {
                logger.LogInformation("[PURGE] Deleting {Count} newer messages (<= 14 days old) in batches.",
                    newerMessagesToDelete.Count);
                foreach (var chunk in newerMessagesToDelete.Chunk(100))
                {
                    switch (chunk.Length)
                    {
                        case 1:
                            await textChannel.DeleteMessageAsync(chunk[0]).ConfigureAwait(false);
                            deletedCount++;
                            break;
                        case > 1:
                            await textChannel.DeleteMessagesAsync(chunk.Where(m => m.Id != Context.Message.Id))
                                .ConfigureAwait(false);
                            deletedCount += chunk.Length;
                            break;
                    }

                    if (newerMessagesToDelete.Count > 100 && chunk.Length > 1)
                        await Task.Delay(1100).ConfigureAwait(false);
                }
            }

            // Delete older messages (one by one)
            if (olderMessagesToDelete.Count > 0)
            {
                logger.LogInformation("[PURGE] Deleting {Count} older messages (> 14 days old) one by one.",
                    olderMessagesToDelete.Count);
                foreach (var message in olderMessagesToDelete)
                    try
                    {
                        await textChannel.DeleteMessageAsync(message.Id).ConfigureAwait(false);
                        deletedCount++;
                        await Task.Delay(1100).ConfigureAwait(false); // Be respectful of rate limits
                    }
                    catch (HttpException exHttp) when (exHttp.HttpCode == HttpStatusCode.NotFound)
                    {
                        logger.LogWarning(
                            "[PURGE] Older message {MessageId} already deleted or too old for single delete API access.",
                            message.Id);
                    }
                    catch (Exception exSingle)
                    {
                        logger.LogError(exSingle, "[PURGE] Failed to delete older message {MessageId} individually.",
                            message.Id);
                    }
            }

            logger.LogInformation("[PURGE] {User} deleted {Count} messages in {Guild}: #{Channel}",
                Context.User.Username, deletedCount, Context.Guild.Name, textChannel.Name);
            var reply = await ReplyAsync($"Deleted {deletedCount} messages.").ConfigureAwait(false);
            await messageCleanup.ScheduleAsync(reply.Channel.Id, reply.Id, 30_000).ConfigureAwait(false);
        }
        catch (HttpException ex)
        {
            logger.LogError(ex, "[PURGE] HTTP error during message deletion.");
            var reply = await ReplyAsync($"An error occurred: {ex.Message}").ConfigureAwait(false);
            await messageCleanup.ScheduleAsync(reply.Channel.Id, reply.Id, 30_000).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[PURGE] General error during message deletion.");
            var reply = await ReplyAsync("An unexpected error occurred while deleting messages.").ConfigureAwait(false);
            await messageCleanup.ScheduleAsync(reply.Channel.Id, reply.Id, 30_000).ConfigureAwait(false);
        }
    }

    private async Task<List<IMessage>> SearchUserMessagesAsync(ITextChannel channel, ulong userId)
    {
        var matches = new List<IMessage>();
        ulong? beforeMessageId = null;
        var oldestCheckedId = ulong.MaxValue;
        await using var history = ReadChannelHistoryAsync(channel).GetAsyncEnumerator();

        while (true)
        {
            var pageCursor = beforeMessageId;
            var results = await Context.Guild.SearchMessagesAsync(new SearchGuildMessages
            {
                ChannelIds = new[] { channel.Id },
                AuthorIds = new[] { userId },
                MaxMessageId = pageCursor ?? Optional<ulong>.Unspecified,
                Limit = DiscordConfig.MaxGuildMessageSearchLimit,
                SortAlgorithm = SortAlgorithm.Timestamp,
                SortDirection = SortDirection.Descending,
                IncludeNsfw = true
            }).ConfigureAwait(false);

            if (results.IndexNotYetAvailable)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, results.RetryAfter ?? 1))).ConfigureAwait(false);
                continue;
            }

            if (results.Messages.Count == 0) break;

            var oldestMessageId = results.Messages.Min(message => message.Id);
            if (oldestMessageId >= pageCursor) break;

            var candidates = results.Messages
                .Where(message => message.Channel.Id == channel.Id && message.Author.Id == userId &&
                                  message.Id != Context.Message.Id &&
                                  (pageCursor is null || message.Id < pageCursor))
                .DistinctBy(message => message.Id)
                .OrderByDescending(message => message.Id);

            foreach (var candidate in candidates)
            {
                // Search pages only contain matches, so use channel history to verify the channel-wide cutoff.
                while (candidate.Id < oldestCheckedId)
                {
                    if (!await history.MoveNextAsync().ConfigureAwait(false)) return matches;
                    oldestCheckedId = history.Current.Min(message => message.Id);
                }

                if (history.Current.Any(message => message.Id == candidate.Id))
                    matches.Add(candidate);
            }

            beforeMessageId = oldestMessageId;
        }

        return matches;
    }

    private async Task<List<IMessage>> ScanChannelMessagesAsync(ITextChannel channel, ulong? userId,
        List<string> keywords)
    {
        var matches = new List<IMessage>();
        await foreach (var batch in ReadChannelHistoryAsync(channel).ConfigureAwait(false))
            matches.AddRange(batch.Where(message =>
                MassPurgeChecker(message, userId, keywords) && message.Id != Context.Message.Id));

        return matches;
    }

    private async IAsyncEnumerable<List<IMessage>> ReadChannelHistoryAsync(ITextChannel channel)
    {
        const int batchSize = 100;
        ulong? beforeMessageId = null;
        var fetchedCount = 0;

        logger.LogInformation("[PURGE] Fetching messages from channel {ChannelName}...", channel.Name);
        while (fetchedCount < MaxMessagesToFetch)
        {
            var messages = beforeMessageId is { } cursor
                ? channel.GetMessagesAsync(cursor, Direction.Before, batchSize)
                : channel.GetMessagesAsync(batchSize);
            var batch = (await messages.FlattenAsync().ConfigureAwait(false)).ToList();
            if (batch.Count == 0) break;

            fetchedCount += batch.Count;
            beforeMessageId = batch[^1].Id;
            if (fetchedCount % 1000 == 0)
                logger.LogInformation("[PURGE] Fetched {Count} messages so far...", fetchedCount);

            yield return batch;
            if (batch.Count < batchSize) break;
        }
    }

    private static bool MassPurgeChecker(IMessage msg, ulong? userIdFilter, List<string> keywords)
    {
        if (userIdFilter.HasValue && msg.Author.Id == userIdFilter.Value) return true;

        if (keywords.Count <= 0) return false;
        var authorNameLower = msg.Author.Username.ToLowerInvariant();
        if (keywords.Any(authorNameLower.Contains)) return true;

        // Check message content
        var contentLower = msg.Content.ToLowerInvariant();
        if (keywords.Any(contentLower.Contains)) return true;

        // Check embeds
        foreach (var embed in msg.Embeds)
        {
            if (embed.Title != null &&
                keywords.Any(k => embed.Title.Contains(k, StringComparison.InvariantCultureIgnoreCase))) return true;
            if (embed.Description != null && keywords.Any(k =>
                    embed.Description.Contains(k, StringComparison.InvariantCultureIgnoreCase))) return true;
            if (embed.Author?.Name != null && keywords.Any(k =>
                    embed.Author.Value.Name.Contains(k, StringComparison.InvariantCultureIgnoreCase))) return true;
            if (embed.Footer?.Text != null && keywords.Any(k =>
                    embed.Footer.Value.Text.Contains(k, StringComparison.InvariantCultureIgnoreCase))) return true;
            if (embed.Image?.Url != null && keywords.Any(k =>
                    embed.Image.Value.Url.Contains(k, StringComparison.InvariantCultureIgnoreCase))) return true;

            foreach (var field in embed.Fields)
            {
                if (!string.IsNullOrEmpty(field.Name) && keywords.Any(k =>
                        field.Name.Contains(k, StringComparison.InvariantCultureIgnoreCase))) return true;
                if (!string.IsNullOrEmpty(field.Value) && keywords.Any(k =>
                        field.Value.Contains(k, StringComparison.InvariantCultureIgnoreCase))) return true;
            }
        }

        // Check attachments
        return msg.Attachments.Any(attachment =>
            !string.IsNullOrEmpty(attachment.Filename) && keywords.Any(k =>
                attachment.Filename.Contains(k, StringComparison.InvariantCultureIgnoreCase)));
    }
}