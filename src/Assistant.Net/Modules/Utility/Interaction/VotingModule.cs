using Assistant.Net.Services.Features;
using Assistant.Net.Services.Features.Logic;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Utility.Interaction;

[Group("poll", "Commands for creating and participating in Elo-based polls.")]
public class VotingModule(ILogger<VotingModule> logger, PollService pollService)
    : InteractionModuleBase<SocketInteractionContext>
{
    private const string VoteButtonPrefix = "poll:vote:";
    private const string SkipButtonPrefix = "poll:skip:";

    [SlashCommand("create", "Set up the candidates for an Elo poll in this channel.")]
    [RequireContext(ContextType.Guild)]
    public async Task CreatePollAsync(
        [Summary(description: "The title or question for the poll.")]
        string title,
        [Summary(description: "Comma-separated list of candidates (at least 2).")]
        string candidates)
    {
        if (Context.Channel is not SocketGuildChannel guildChannel)
        {
            await RespondAsync("This command can only be used in server channels.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        var candidateList = candidates.Split(',')
            .Select(c => c.Trim())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct()
            .ToList();

        if (candidateList.Count < 2)
        {
            await RespondAsync("Please provide at least two unique, non-empty candidates separated by commas.",
                ephemeral: true).ConfigureAwait(false);
            return;
        }

        if (!pollService.CreatePoll(guildChannel.Id, Context.User.Id, title, candidateList, out _,
                out var errorMessage))
        {
            await RespondAsync(errorMessage, ephemeral: true).ConfigureAwait(false);
            return;
        }

        var container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder($"# 📊 New Poll Created: {title}"))
            .WithTextDisplay(new TextDisplayBuilder($"Created by {Context.User.Mention}"))
            .WithSeparator()
            .WithTextDisplay(new TextDisplayBuilder(
                $"**Candidates:**\n{string.Join("\n", candidateList.Select(c => $"- {c}"))}"))
            .WithSeparator()
            .WithTextDisplay(new TextDisplayBuilder("*Use `/poll vote` to cast your votes!*"));

        var components = new ComponentBuilderV2().WithContainer(container).Build();

        await RespondAsync(components: components, flags: MessageFlags.ComponentsV2).ConfigureAwait(false);
        logger.LogInformation("Created Elo poll '{Title}' in Channel {ChannelId} by User {UserId}", title,
            guildChannel.Id, Context.User.Id);
    }

    [SlashCommand("vote", "Cast your votes in the active poll for this channel.")]
    [RequireContext(ContextType.Guild)]
    public async Task VoteAsync()
    {
        if (Context.Channel is not SocketGuildChannel guildChannel)
        {
            await RespondAsync("This command can only be used in server channels.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        if (!pollService.TryGetPoll(guildChannel.Id, out var eloSystem) || eloSystem == null)
        {
            await RespondAsync("There is no active poll in this channel.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var userState = pollService.StartVotingSession(Context.User.Id, guildChannel.Id, eloSystem,
            out var errorMessage);
        if (userState != null)
            await RespondEphemeralVotePromptAsync(eloSystem, userState).ConfigureAwait(false);
        else
            await RespondAsync(errorMessage, ephemeral: true).ConfigureAwait(false);
    }

    [SlashCommand("results", "End the current poll in this channel and display the results.")]
    [RequireContext(ContextType.Guild)]
    public async Task PollResultsAsync()
    {
        if (Context.Channel is not SocketGuildChannel guildChannel)
        {
            await RespondAsync("This command can only be used in server channels.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        if (!pollService.TryGetPoll(guildChannel.Id, out var eloSystem) || eloSystem == null)
        {
            await RespondAsync("There is no active poll in this channel.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var guildUser = Context.User as SocketGuildUser;
        if (eloSystem.CreatorId != Context.User.Id && (guildUser == null || !guildUser.GuildPermissions.ManageGuild))
        {
            await RespondAsync(
                $"Only the poll creator (<@{eloSystem.CreatorId}>) or an administrator can end the poll.",
                ephemeral: true).ConfigureAwait(false);
            return;
        }

        if (pollService.TryEndPoll(guildChannel.Id, out var endedPoll) && endedPoll != null)
        {
            var resultsComponent = endedPoll.GenerateResultsComponent();
            await RespondAsync(components: resultsComponent, flags: MessageFlags.ComponentsV2).ConfigureAwait(false);
            logger.LogInformation("Ended Elo poll '{Title}' in Channel {ChannelId} by User {UserId}",
                endedPoll.Title, guildChannel.Id, Context.User.Id);
        }
        else
        {
            await RespondAsync("Failed to remove the poll. It might have been ended already.", ephemeral: true)
                .ConfigureAwait(false);
            logger.LogWarning("Failed to remove poll for Channel {ChannelId} during results command.",
                guildChannel.Id);
        }
    }

    [ComponentInteraction(VoteButtonPrefix + "*:*:*", true)]
    public Task HandleVoteButtonAsync(string sessionId, int pairIndex, int candidateIndex) =>
        AdvanceVotingAsync(sessionId, pairIndex, candidateIndex == 0);

    [ComponentInteraction(SkipButtonPrefix + "*:*", true)]
    public Task HandleSkipButtonAsync(string sessionId, int pairIndex) =>
        AdvanceVotingAsync(sessionId, pairIndex, null);

    private async Task AdvanceVotingAsync(string sessionId, int pairIndex, bool? preferFirstCandidate)
    {
        if (Context.Interaction is not SocketMessageComponent component) return;

        if (!Guid.TryParseExact(sessionId, "N", out var id) ||
            !pollService.TryAdvanceVotingSession(Context.User.Id, Context.Channel.Id, id, pairIndex,
                preferFirstCandidate, out var userState, out var eloSystem) ||
            userState == null || eloSystem == null)
        {
            await component.RespondAsync(
                    "This voting prompt is no longer active for you. Use your current prompt or try `/poll vote`.",
                    ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        await component.DeferAsync(true).ConfigureAwait(false);
        await RespondEphemeralVotePromptAsync(eloSystem, userState, component).ConfigureAwait(false);
    }

    private async Task RespondEphemeralVotePromptAsync(EloRatingSystem eloSystem, UserVotingState userState,
        IComponentInteraction? interaction = null)
    {
        var currentPair = userState.GetCurrentPair();

        if (currentPair == null)
        {
            var completionContainer = new ContainerBuilder()
                .WithTextDisplay(new TextDisplayBuilder("✅ **Voting Complete!**"))
                .WithTextDisplay(
                    new TextDisplayBuilder(
                        "Thank you for participating. The results will be shown when the poll ends."));

            var components = new ComponentBuilderV2().WithContainer(completionContainer).Build();

            if (interaction != null)
                await interaction.ModifyOriginalResponseAsync(props =>
                {
                    props.Content = "";
                    props.Components = components;
                    props.Flags = MessageFlags.ComponentsV2;
                }).ConfigureAwait(false);
            else
                await RespondAsync(components: components, ephemeral: true, flags: MessageFlags.ComponentsV2)
                    .ConfigureAwait(false);

            logger.LogInformation("User {UserId} completed voting for poll '{Title}' in Channel {ChannelId}",
                userState.UserId, eloSystem.Title, userState.ChannelId);
        }
        else
        {
            var (c1, c2) = currentPair.Value;
            var buttonContext = $"{userState.SessionId:N}:{userState.CurrentPairIndex}";
            var progress = $"Pair {userState.CurrentPairIndex + 1} of {userState.ShuffledPairs.Count}";

            var promptContainer = new ContainerBuilder()
                .WithTextDisplay(new TextDisplayBuilder($"**{eloSystem.Title}** | {progress}"))
                .WithSeparator()
                .WithTextDisplay(new TextDisplayBuilder("Which do you prefer?"))
                .WithActionRow(row => row
                    .WithButton(c1,
                        $"{VoteButtonPrefix}{buttonContext}:0")
                    .WithButton(c2,
                        $"{VoteButtonPrefix}{buttonContext}:1"))
                .WithActionRow(row => row
                    .WithButton("Skip", $"{SkipButtonPrefix}{buttonContext}",
                        ButtonStyle.Secondary, new Emoji("⏩")));

            var components = new ComponentBuilderV2().WithContainer(promptContainer).Build();

            if (interaction != null)
                await interaction.ModifyOriginalResponseAsync(props =>
                {
                    props.Content = "";
                    props.Components = components;
                    props.Flags = MessageFlags.ComponentsV2;
                }).ConfigureAwait(false);
            else
                await RespondAsync(components: components, ephemeral: true, flags: MessageFlags.ComponentsV2)
                    .ConfigureAwait(false);
        }
    }
}