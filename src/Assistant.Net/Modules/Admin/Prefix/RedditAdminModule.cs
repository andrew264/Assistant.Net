using System.Text;
using Assistant.Net.Data.Enums;
using Assistant.Net.Modules.Shared.Attributes;
using Assistant.Net.Options;
using Assistant.Net.Services.Data;
using Discord;
using Discord.Commands;
using Microsoft.Extensions.Options;

namespace Assistant.Net.Modules.Admin.Prefix;

[Group("reddit")]
[RequireBotOwnerCommand]
public class RedditAdminModule(BotSettingsService botSettingsService, IOptions<DiscordOptions> discordOptions)
    : ModuleBase<SocketCommandContext>
{
    [Command("meme", RunMode = RunMode.Async)]
    public Task MemeAsync(string action = "", [Remainder] string? subreddits = null) =>
        ManageAsync(BotSettingKey.MemeSubreddits, "meme", action, subreddits);

    [Command("nsfw", RunMode = RunMode.Async)]
    public Task NsfwAsync(string action = "", [Remainder] string? subreddits = null) =>
        ManageAsync(BotSettingKey.NsfwSubreddits, "nsfw", action, subreddits);

    private async Task ManageAsync(BotSettingKey key, string command, string action, string? subreddits)
    {
        action = action.ToLowerInvariant();
        if (action == "list")
        {
            var names = await botSettingsService.GetSubredditsAsync(key).ConfigureAwait(false);
            if (names.Count == 0)
            {
                await ReplyAsync("None configured.", allowedMentions: AllowedMentions.None).ConfigureAwait(false);
                return;
            }

            var list = string.Join("\n", names.Select(name => $"r/{name}"));
            if (list.Length <= 2000)
            {
                await ReplyAsync(list, allowedMentions: AllowedMentions.None).ConfigureAwait(false);
            }
            else
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(list));
                await Context.Channel.SendFileAsync(stream, $"{command}-subreddits.txt",
                    allowedMentions: AllowedMentions.None).ConfigureAwait(false);
            }

            return;
        }

        if (action is not ("add" or "remove") || string.IsNullOrWhiteSpace(subreddits))
        {
            var prefix = discordOptions.Value.Prefix;
            await ReplyAsync(
                $"Usage: `{prefix}reddit {command} list` or `{prefix}reddit {command} <add|remove> <subreddit, ...>`",
                allowedMentions: AllowedMentions.None).ConfigureAwait(false);
            return;
        }

        var result = action == "add"
            ? await botSettingsService.AddSubredditsAsync(key, subreddits).ConfigureAwait(false)
            : await botSettingsService.RemoveSubredditsAsync(key, subreddits).ConfigureAwait(false);
        var summary = action == "add"
            ? $"Added {result.ChangedCount}. Already configured {result.UnchangedCount}."
            : $"Removed {result.ChangedCount}. Missing {result.UnchangedCount}.";
        if (result.InvalidCount > 0)
            summary += $" Skipped {result.InvalidCount} invalid entries.";
        await ReplyAsync($"{summary} Total configured {result.TotalCount}.", allowedMentions: AllowedMentions.None)
            .ConfigureAwait(false);
    }
}