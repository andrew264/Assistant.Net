using Assistant.Net.Services.Music;
using Assistant.Net.Services.Music.Logic;
using Assistant.Net.Utilities.Ui;
using Discord;
using Discord.Interactions;
using Lavalink4NET.Clients;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Music.Interaction;

[Group("queue", "Manage the song queue.")]
[CommandContextType(InteractionContextType.Guild)]
public class QueueInteractionModule(
    MusicService musicService,
    ILogger<QueueInteractionModule> logger)
    : MusicInteractionModuleBase(musicService, logger)
{
    private async Task ModifyOrFollowupWithQueueAsync(CustomPlayer player, int currentPage, ulong interactionMessageId,
        bool ephemeral = false)
    {
        var (components, error) =
            MusicService.BuildQueueComponents(player, currentPage, interactionMessageId, Context.User.Id);

        if (error != null)
            components = new ComponentBuilderV2().WithTextDisplay(error).Build();

        try
        {
            await ModifyOriginalResponseAsync(props =>
            {
                props.Content = null;
                props.Components = components;
                props.Flags = MessageFlags.ComponentsV2;
            }).ConfigureAwait(false);
        }
        catch
        {
            if (!ephemeral)
                await FollowupAsync(components: components, ephemeral: ephemeral, flags: MessageFlags.ComponentsV2)
                    .ConfigureAwait(false);
            else
                Logger.LogWarning(
                    "Failed to modify original ephemeral response for queue. User: {UserId}, InteractionMsgId: {MsgId}",
                    Context.User.Id, interactionMessageId);
        }
    }


    [SlashCommand("view", "View the current song queue.")]
    public async Task ViewQueueAsync()
    {
        var (player, _) = await GetVerifiedPlayerAsync().ConfigureAwait(false);
        if (player is null) return;

        await RespondAsync("Fetching queue...").ConfigureAwait(false);
        var initialResponse = await GetOriginalResponseAsync().ConfigureAwait(false);
        await ModifyOrFollowupWithQueueAsync(player, 1, initialResponse.Id).ConfigureAwait(false);
    }

    [ComponentInteraction("queue_page_action:*:*:*:*", true)]
    public async Task HandleQueuePageAction(ulong requesterId, ulong interactionMessageId, int currentPage,
        string action)
    {
        if (Context.User.Id != requesterId)
        {
            await RespondAsync("This is not your queue interaction!", ephemeral: true).ConfigureAwait(false);
            return;
        }

        await DeferAsync().ConfigureAwait(false);

        var (player, _) = await GetVerifiedPlayerAsync().ConfigureAwait(false);
        if (player is null) return;

        var totalPages = MusicUiFactory.GetQueuePageCount(player.Queue.Count);
        var newPage = currentPage;

        switch (action)
        {
            case "prev":
            {
                newPage = currentPage - 1;
                if (newPage < 1) newPage = totalPages;
                break;
            }
            case "next":
            {
                newPage = currentPage + 1;
                if (newPage > totalPages) newPage = 1;
                break;
            }
        }

        await ModifyOrFollowupWithQueueAsync(player, newPage, interactionMessageId).ConfigureAwait(false);
    }

    [SlashCommand("remove", "Remove a song from the queue by its 1-based index.")]
    public async Task RemoveAsync([Summary("index", "The index of the song to remove from the queue.")] int index)
    {
        var (player, _) = await GetVerifiedPlayerAsync(memberBehavior: MemberVoiceStateBehavior.RequireSame)
            .ConfigureAwait(false);
        if (player is null) return;

        await DeferAsync().ConfigureAwait(false);
        var (success, _, message) = await MusicService.RemoveFromQueueAsync(player, index).ConfigureAwait(false);
        await FollowupAsync(message, ephemeral: !success).ConfigureAwait(false);
    }

    [SlashCommand("clear", "Clear the entire song queue.")]
    public async Task ClearAsync()
    {
        var (player, _) = await GetVerifiedPlayerAsync(memberBehavior: MemberVoiceStateBehavior.RequireSame)
            .ConfigureAwait(false);
        if (player is null) return;

        await DeferAsync().ConfigureAwait(false);
        var (success, message) = await MusicService.ClearQueueAsync(player).ConfigureAwait(false);
        await FollowupAsync(message, ephemeral: !success).ConfigureAwait(false);
    }

    [SlashCommand("shuffle", "Shuffle the songs in the queue.")]
    public async Task ShuffleAsync()
    {
        var (player, _) = await GetVerifiedPlayerAsync(memberBehavior: MemberVoiceStateBehavior.RequireSame)
            .ConfigureAwait(false);
        if (player is null) return;

        await DeferAsync().ConfigureAwait(false);
        var (success, message) = await MusicService.ShuffleQueueAsync(player).ConfigureAwait(false);
        await FollowupAsync(message, ephemeral: !success).ConfigureAwait(false);

        if (success)
        {
            var followupResponse = await GetOriginalResponseAsync().ConfigureAwait(false);
            await ModifyOrFollowupWithQueueAsync(player, 1, followupResponse.Id).ConfigureAwait(false);
        }
    }

    [SlashCommand("move", "Move a song within the queue.")]
    public async Task MoveAsync(
        [Summary("from_index", "The current 1-based index of the song.")]
        int fromIndex,
        [Summary("to_index", "The new 1-based index for the song.")]
        int toIndex)
    {
        var (player, _) = await GetVerifiedPlayerAsync(memberBehavior: MemberVoiceStateBehavior.RequireSame)
            .ConfigureAwait(false);
        if (player is null) return;

        await DeferAsync().ConfigureAwait(false);
        var (success, _, message) =
            await MusicService.MoveInQueueAsync(player, fromIndex, toIndex).ConfigureAwait(false);
        await FollowupAsync(message, ephemeral: !success).ConfigureAwait(false);
    }

    [SlashCommand("loop", "Toggle looping for the entire queue.")]
    public async Task LoopQueueAsync()
    {
        var (player, _) = await GetVerifiedPlayerAsync(memberBehavior: MemberVoiceStateBehavior.RequireSame)
            .ConfigureAwait(false);
        if (player is null) return;

        await DeferAsync().ConfigureAwait(false);
        var (_, message) = MusicService.ToggleQueueLoop(player);
        await FollowupAsync(message).ConfigureAwait(false);
    }
}