using Assistant.Net.Models.Music;
using Assistant.Net.Modules.Shared.Autocomplete;
using Assistant.Net.Services.Music;
using Assistant.Net.Utilities;
using Discord;
using Discord.Interactions;
using Lavalink4NET.Clients;
using Lavalink4NET.Players;
using Lavalink4NET.Tracks;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Music.Interaction;

[CommandContextType(InteractionContextType.Guild)]
public class PlayInteractionModule(MusicService musicService, ILogger<PlayInteractionModule> logger)
    : MusicInteractionModuleBase(musicService, logger)
{
    private async Task HandleSearchResultsUi(IReadOnlyList<LavalinkTrack> tracks, string originalQuery)
    {
        var topTracks = tracks.Take(5).ToList();
        if (topTracks.Count == 0)
        {
            await RespondOrFollowupAsync("No search results found.", true).ConfigureAwait(false);
            return;
        }

        var container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder($"**🔎 Search Results for:** `{originalQuery.Truncate(100)}`"))
            .WithTextDisplay(new TextDisplayBuilder("*Select a track to add to the queue:*"))
            .WithSeparator();

        foreach (var track in topTracks)
        {
            var trackInfo = $"**{track.Title.Truncate(80)}**\nby {track.Author.Truncate(80)}\n" +
                            $"Duration: {track.Duration:mm\\:ss} | Source: {track.SourceName ?? "Unknown"}";
            if (track.Uri is null)
            {
                container.WithTextDisplay(
                    new TextDisplayBuilder($"{trackInfo}\n*Cannot be selected via button (Missing URI)*"));
                continue;
            }

            var customId = MusicService.CreateSearchSelectionId(Context.User.Id, track.Uri);
            container.WithSection(new SectionBuilder()
                .AddComponent(new TextDisplayBuilder(trackInfo))
                .WithAccessory(new ButtonBuilder("Select", customId, ButtonStyle.Secondary)));
        }

        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Cancel", $"play_search_cancel:{Context.User.Id}", ButtonStyle.Danger));

        var components = new ComponentBuilderV2().WithContainer(container).Build();

        await RespondOrFollowupAsync(components: components, ephemeral: true)
            .ConfigureAwait(false);
    }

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

        if (string.IsNullOrWhiteSpace(query)) // No query means pause/resume
        {
            var (success, message) = await MusicService.PauseOrResumeAsync(player, Context.User).ConfigureAwait(false);
            await RespondOrFollowupAsync(message, !success).ConfigureAwait(false);
            return;
        }

        var loadResult = await MusicService.LoadAndQueueTrackAsync(player, query, Context.User).ConfigureAwait(false);

        await (loadResult switch
        {
            TrackLoaded(var track, _) => ConfirmAndStartAsync(
                $"Added to queue: {track.Title.AsMarkdownLink(track.Uri?.ToString())}"),
            PlaylistLoaded(var tracks, var playlist, var originalQuery) => ConfirmAndStartAsync(
                $"Added {tracks.Count} tracks from playlist '{playlist.Name.AsMarkdownLink(originalQuery)}' to queue."),
            SearchResultsLoaded(var tracks, var originalQuery) => HandleSearchResultsUi(tracks, originalQuery),
            NoMatchesResult(var originalQuery) => RespondOrFollowupAsync($"❌ No results found for: `{originalQuery}`",
                true),
            LoadFailedResult(var error, _) => RespondOrFollowupAsync($"❌ Failed to load track(s): {error}", true)
        }).ConfigureAwait(false);

        async Task ConfirmAndStartAsync(string message)
        {
            await RespondOrFollowupAsync(message).ConfigureAwait(false);
            await MusicService.StartPlaybackIfNeededAsync(player).ConfigureAwait(false);
        }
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