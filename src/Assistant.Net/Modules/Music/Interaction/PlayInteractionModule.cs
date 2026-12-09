using Assistant.Net.Models.Music;
using Assistant.Net.Modules.Shared.Autocomplete;
using Assistant.Net.Services.Music;
using Assistant.Net.Utilities;
using Discord;
using Discord.Interactions;
using Lavalink4NET.Clients;
using Lavalink4NET.Players;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Music.Interaction;

[CommandContextType(InteractionContextType.Guild)]
public class PlayInteractionModule(MusicService musicService, ILogger<PlayInteractionModule> logger)
    : MusicInteractionModuleBase(musicService, logger)
{
    [SlashCommand("play", "Plays music.", runMode: RunMode.Async)]
    public async Task PlaySlashCommand(
        [Summary(description: "Song name or URL to play.")] [Autocomplete(typeof(MusicQueryAutocompleteProvider))]
        string? query = null)
    {
        await DeferAsync().ConfigureAwait(false);

        var connectToVoice = !string.IsNullOrWhiteSpace(query);
        var (player, isError) = await GetVerifiedPlayerAsync(
            connectToVoice ? PlayerChannelBehavior.Join : PlayerChannelBehavior.None,
            connectToVoice ? MemberVoiceStateBehavior.RequireSame : MemberVoiceStateBehavior.Ignore
        ).ConfigureAwait(false);

        if (isError || player is null) return;

        await MusicService.HandlePlayRequestAsync(player, Context.User, query, null,
            "*Select a track to add to the queue:*",
            (message, isError) => RespondOrFollowupAsync(message, isError),
            components => RespondOrFollowupAsync(components: components, ephemeral: true)).ConfigureAwait(false);
    }

    [ComponentInteraction("play_search:*:*", true)]
    public async Task HandleSearchResultSelection(ulong requesterId, string token)
    {
        if (Context.User.Id != requesterId)
        {
            await RespondAsync("Only the person who started the search can select a track.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        var uri = MusicService.GetSearchSelectionUri(requesterId, token);
        if (uri is null)
        {
            await RespondAsync("This search result has expired. Run the search again.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        await DeferAsync().ConfigureAwait(false);

        var (player, isError) = await GetVerifiedPlayerAsync(
            PlayerChannelBehavior.Join,
            MemberVoiceStateBehavior.RequireSame
        ).ConfigureAwait(false);

        if (isError || player is null) return;

        var track = await MusicService.GetTrackFromSearchSelectionAsync(player, uri).ConfigureAwait(false);

        if (track is not null)
        {
            await player.Queue.AddAsync(new CustomTrackQueueItem(track, requesterId)).ConfigureAwait(false);

            var confirmationContainer = new ContainerBuilder()
                .WithTextDisplay(
                    new TextDisplayBuilder(
                        $"✅ **Added to queue:** {track.Title.AsMarkdownLink(track.Uri?.ToString())}"));

            var components = new ComponentBuilderV2().WithContainer(confirmationContainer).Build();

            await ModifyOriginalResponseAsync(props => { props.Components = components; }).ConfigureAwait(false);

            await MusicService.StartPlaybackIfNeededAsync(player).ConfigureAwait(false);
        }
        else
        {
            var errorContainer = new ContainerBuilder()
                .WithAccentColor(Color.Red)
                .WithTextDisplay(new TextDisplayBuilder("❌ **Failed to load the selected track.**"));
            var components = new ComponentBuilderV2().WithContainer(errorContainer).Build();

            await ModifyOriginalResponseAsync(props => { props.Components = components; }).ConfigureAwait(false);
        }
    }

    [ComponentInteraction("play_search_cancel:*", true)]
    public async Task HandleSearchCancel(ulong requesterId)
    {
        if (Context.User.Id != requesterId)
        {
            await RespondAsync("This is not your search.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        await DeferAsync().ConfigureAwait(false);
        await (await GetOriginalResponseAsync().ConfigureAwait(false)).DeleteAsync().ConfigureAwait(false);
    }
}