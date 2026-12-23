using System.Text;
using Assistant.Net.Data.Enums;
using Assistant.Net.Services.Data;
using Assistant.Net.Utilities;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Games.Interaction;

[Group("gamestats", "Commands for viewing game statistics.")]
[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public class GameStatsModule(
    GameStatsService gameStatsService,
    ILogger<GameStatsModule> logger,
    DiscordSocketClient client)
    : InteractionModuleBase<SocketInteractionContext>
{
    private const int ResultsPerPage = 10;
    private const int ExpandedLeaderboardCount = 3;

    [SlashCommand("leaderboard", "Shows the leaderboard for a game in this server.")]
    public async Task LeaderboardAsync(
        [Summary("game", "The game to show the leaderboard for.")]
        GameType gameType)
    {
        await DeferAsync().ConfigureAwait(false);
        var guildId = Context.Guild.Id;

        var gameName = GetGameDisplayName(gameType);

        try
        {
            var leaderboardData = await gameStatsService.GetLeaderboardAsync(guildId, gameType, ResultsPerPage)
                .ConfigureAwait(false);

            if (leaderboardData.Count == 0)
            {
                await FollowupAsync($"No stats found for {gameName.CapitalizeFirstLetter()} in this server yet.")
                    .ConfigureAwait(false);
                return;
            }

            var container = new ContainerBuilder()
                .WithAccentColor(Color.Gold);

            if (!string.IsNullOrEmpty(Context.Guild.IconUrl))
                container.WithSection(section =>
                {
                    section.AddComponent(
                        new TextDisplayBuilder($"# {gameName.CapitalizeFirstLetter()} Leaderboard"));
                    section.AddComponent(new TextDisplayBuilder($"Top players in {Context.Guild.Name}"));
                    section.WithAccessory(new ThumbnailBuilder
                    {
                        Media = new UnfurledMediaItemProperties { Url = Context.Guild.IconUrl },
                        Size = ThumbnailSize.Medium
                    });
                });
            else
                container
                    .WithTextDisplay(new TextDisplayBuilder($"# {gameName.CapitalizeFirstLetter()} Leaderboard"))
                    .WithTextDisplay(new TextDisplayBuilder($"Top players in {Context.Guild.Name}"));

            container.WithSeparator();

            var topCount = Math.Min(ExpandedLeaderboardCount, leaderboardData.Count);
            for (var i = 0; i < topCount; i++)
            {
                var entry = leaderboardData[i];
                var user = await client.Rest.GetUserAsync(entry.UserId).ConfigureAwait(false);
                var userName = user?.ToString() ?? $"User ID: {entry.UserId}";
                var userAvatarUrl = user?.GetDisplayAvatarUrl() ?? user?.GetDefaultAvatarUrl();

                var userSection = new SectionBuilder()
                    .AddComponent(new TextDisplayBuilder($"**{i + 1}.** {userName}"))
                    .AddComponent(new TextDisplayBuilder(
                        $"**Elo:** {entry.Record.Elo:F1} (W:{entry.Record.Wins} L:{entry.Record.Losses} T:{entry.Record.Ties})"));

                if (userAvatarUrl != null)
                    userSection.WithAccessory(new ThumbnailBuilder
                    {
                        Media = new UnfurledMediaItemProperties { Url = userAvatarUrl },
                        Size = ThumbnailSize.Medium
                    });

                container.WithSection(userSection);
            }

            if (leaderboardData.Count > ExpandedLeaderboardCount)
            {
                var restBuilder = new StringBuilder();
                for (var i = ExpandedLeaderboardCount; i < leaderboardData.Count; i++)
                {
                    var entry = leaderboardData[i];
                    var user = await client.Rest.GetUserAsync(entry.UserId).ConfigureAwait(false);
                    var userName = user?.ToString() ?? $"User ID: {entry.UserId}";
                    restBuilder.AppendLine(
                        $"**{i + 1}.** {userName} — Elo {entry.Record.Elo:F1} (W:{entry.Record.Wins} L:{entry.Record.Losses} T:{entry.Record.Ties})");
                }

                var rangeLabel = leaderboardData.Count == ExpandedLeaderboardCount + 1
                    ? $"Rank #{leaderboardData.Count}"
                    : $"Ranks #{ExpandedLeaderboardCount + 1}–#{leaderboardData.Count}";

                container.WithCollapsible(collapsible => collapsible.AddItem(
                    rangeLabel,
                    [new TextDisplayBuilder(restBuilder.ToString().TrimEnd())],
                    $"{leaderboardData.Count - ExpandedLeaderboardCount} more player(s)",
                    false));
            }
            else
            {
                container.WithSeparator();
            }

            container.WithTextDisplay(new TextDisplayBuilder(
                $"*Generated {DateTime.UtcNow.GetRelativeTime()}*"));

            var components = new ComponentBuilderV2().WithContainer(container).Build();
            await FollowupAsync(components: components, flags: MessageFlags.ComponentsV2).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error fetching leaderboard for {GameName} in Guild {GuildId}", gameName, guildId);
            await FollowupAsync("An error occurred while fetching the leaderboard.").ConfigureAwait(false);
        }
    }

    [SlashCommand("stats", "Shows game statistics for a user in this server.")]
    public async Task StatsAsync(
        [Summary("user", "The user to show stats for (defaults to you).")]
        IUser? user = null,
        [Summary("game", "The specific game to show stats for (defaults to all games).")]
        GameType? gameType = null)
    {
        await DeferAsync().ConfigureAwait(false);
        var guildId = Context.Guild.Id;
        var targetUser = user ?? Context.User;

        try
        {
            var userStatsList =
                await gameStatsService.GetUserGuildStatsAsync(targetUser.Id, guildId).ConfigureAwait(false);

            if (userStatsList.Count == 0)
            {
                await FollowupAsync($"{targetUser.Mention} hasn't played any recorded games in this server yet.")
                    .ConfigureAwait(false);
                return;
            }

            var userColor = (targetUser as IGuildUser)?.TopRoleColor;
            var container = new ContainerBuilder()
                .WithAccentColor(userColor)
                .WithSection(section =>
                {
                    section.AddComponent(new TextDisplayBuilder($"# Game Stats for {targetUser.Username}"));
                    section.AddComponent(new TextDisplayBuilder($"in {Context.Guild.Name}"));
                    section.WithAccessory(new ThumbnailBuilder
                    {
                        Media = new UnfurledMediaItemProperties
                            { Url = targetUser.GetDisplayAvatarUrl() ?? targetUser.GetDefaultAvatarUrl() },
                        Size = ThumbnailSize.Medium
                    });
                });

            var hasStatsToShow = false;

            if (gameType.HasValue)
            {
                var selectedGameName = GetGameDisplayName(gameType.Value);
                var stats = userStatsList.FirstOrDefault(s => s.GameType == gameType.Value);

                if (stats != null)
                {
                    var record = stats.Record;

                    var statsText = new StringBuilder()
                        .AppendLine($"**Elo:** {record.Elo:F1}")
                        .AppendLine($"**Record:** {record.Wins} Wins / {record.Losses} Losses / {record.Ties} Ties")
                        .AppendLine($"**Total Matches:** {record.TotalMatches}")
                        .AppendLine($"**Win Rate:** {record.WinRate:F1}%")
                        .ToString();

                    container
                        .WithSeparator()
                        .WithTextDisplay(new TextDisplayBuilder($"## {selectedGameName}"))
                        .WithTextDisplay(new TextDisplayBuilder(statsText));
                    hasStatsToShow = true;
                }
                else
                {
                    await FollowupAsync(
                            $"{targetUser.Mention} hasn't played {selectedGameName} in this server yet.")
                        .ConfigureAwait(false);
                    return;
                }
            }
            else
            {
                var knownGames = userStatsList.OrderBy(s => s.GameType).ToList();

                if (knownGames.Count > 0)
                {
                    container.WithCollapsible(collapsible =>
                    {
                        foreach (var gStats in knownGames)
                        {
                            var gName = GetGameDisplayName(gStats.GameType);
                            var record = gStats.Record;
                            var statsText = new StringBuilder()
                                .AppendLine($"**Elo:** {record.Elo:F1}")
                                .AppendLine(
                                    $"**Record:** {record.Wins} Wins / {record.Losses} Losses / {record.Ties} Ties")
                                .AppendLine($"**Total Matches:** {record.TotalMatches}")
                                .AppendLine($"**Win Rate:** {record.WinRate:F1}%")
                                .ToString()
                                .TrimEnd();

                            collapsible.AddItem(
                                $"{gName.CapitalizeFirstLetter()} — Elo {record.Elo:F1}".Truncate(100),
                                [new TextDisplayBuilder(statsText)],
                                $"W:{record.Wins} L:{record.Losses} T:{record.Ties} • {record.WinRate:F1}% win rate"
                                    .Truncate(100),
                                false);
                        }
                    });
                    hasStatsToShow = true;
                }
            }

            if (!hasStatsToShow)
            {
                await FollowupAsync($"{targetUser.Mention} hasn't played any recorded games in this server yet.")
                    .ConfigureAwait(false);
                return;
            }

            if (gameType.HasValue)
                container.WithSeparator();

            container.WithTextDisplay(new TextDisplayBuilder($"*Stats as of {DateTime.UtcNow.GetRelativeTime()}*"));

            var components = new ComponentBuilderV2().WithContainer(container).Build();
            await FollowupAsync(components: components, flags: MessageFlags.ComponentsV2).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error fetching stats for User {UserId} in Guild {GuildId} (Game: {GameName})",
                targetUser.Id, guildId, gameType?.ToString() ?? "All");
            await FollowupAsync("An error occurred while fetching stats.").ConfigureAwait(false);
        }
    }

    private static string GetGameDisplayName(GameType gameType) => gameType switch
    {
        GameType.TicTacToe => "Tic-Tac-Toe",
        GameType.Rps => "Rock Paper Scissors",
        GameType.HandCricket => "Hand Cricket",
        _ => gameType.ToString()
    };
}