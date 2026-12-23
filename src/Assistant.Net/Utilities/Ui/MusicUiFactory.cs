using System.Globalization;
using System.Text;
using Assistant.Net.Models.Lyrics;
using Assistant.Net.Models.Music;
using Assistant.Net.Services.Music.Logic;
using Discord;
using Lavalink4NET.Players;
using Lavalink4NET.Players.Queued;
using Lavalink4NET.Tracks;

namespace Assistant.Net.Utilities.Ui;

public static class MusicUiFactory
{
    private const string NpCustomIdPrefix = "np";
    private const string LyricsPageButtonPrefix = "lyrics_page";
    private const int QueueItemsPerPage = 10;
    private const int WrappedItemsPerPage = 5;
    private const int WrappedExpandedCount = 3;
    private const int UpNextPreviewCount = 5;

    internal static MessageComponent? BuildSearchResults(
        IReadOnlyList<LavalinkTrack> tracks, string originalQuery, ulong requesterId, string selectionPrompt,
        Func<ulong, Uri, string> createSelectionId)
    {
        var topTracks = tracks.Take(5).ToList();
        if (topTracks.Count == 0) return null;

        var container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder($"**🔎 Search Results for:** `{originalQuery.Truncate(100)}`"))
            .WithTextDisplay(new TextDisplayBuilder(selectionPrompt))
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

            var customId = createSelectionId(requesterId, track.Uri);
            container.WithSection(new SectionBuilder()
                .AddComponent(new TextDisplayBuilder(trackInfo))
                .WithAccessory(new ButtonBuilder("Select", customId, ButtonStyle.Secondary)));
        }

        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Cancel", $"play_search_cancel:{requesterId}", ButtonStyle.Danger));

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    internal static int GetQueuePageCount(int queueCount) =>
        Math.Max(1, (int)Math.Ceiling((double)queueCount / QueueItemsPerPage));

    public static (MessageComponent? Components, string? ErrorMessage) BuildQueueComponents(
        CustomPlayer player,
        int currentPage,
        ulong interactionMessageId,
        ulong requesterId)
    {
        if (player.CurrentTrack is null && player.Queue.IsEmpty) return (null, "The queue is empty.");

        var container = new ContainerBuilder();

        if (player.CurrentTrack is not null)
        {
            var title = $"## {player.CurrentTrack.Title.AsMarkdownLink(player.CurrentTrack.Uri?.ToString())}";
            var customCurrentItem = player.CurrentItem?.As<CustomTrackQueueItem>();
            if (customCurrentItem != null) title += $"\nAdded by <@{customCurrentItem.RequesterId}>";

            if (player.CurrentTrack.ArtworkUri is not null)
                container.WithSection(new SectionBuilder()
                    .AddComponent(new TextDisplayBuilder(title))
                    .WithAccessory(new ThumbnailBuilder
                    {
                        Media = new UnfurledMediaItemProperties { Url = player.CurrentTrack.ArtworkUri.ToString() },
                        Size = ThumbnailSize.Small
                    }));
            else
                container.WithTextDisplay(new TextDisplayBuilder(title));
        }
        else
        {
            container.WithTextDisplay(new TextDisplayBuilder("**Queue**\n*Nothing is currently playing.*"));
        }

        container.WithSeparator();

        var queueCount = player.Queue.Count;
        if (queueCount > 0)
        {
            var totalPages = GetQueuePageCount(queueCount);
            currentPage = Math.Clamp(currentPage, 1, totalPages);

            container.WithTextDisplay(new TextDisplayBuilder($"## Next Up ({currentPage}/{totalPages})"));

            var firstIndex = (currentPage - 1) * QueueItemsPerPage;
            var lastIndex = Math.Min(firstIndex + QueueItemsPerPage, queueCount);

            var queueListBuilder = new StringBuilder();
            for (var i = firstIndex; i < lastIndex; i++)
            {
                var trackItem = player.Queue[i];
                if (trackItem.Track is null) continue;

                var trackTitle =
                    $"{i + 1}. {trackItem.Track.Title.Truncate(100).AsMarkdownLink(trackItem.Track.Uri?.ToString())}";
                queueListBuilder.AppendLine(trackTitle);

                var customItem = trackItem.As<CustomTrackQueueItem>();
                var requesterInfo = customItem is not null
                    ? $"Added by <@{customItem.RequesterId}>"
                    : "Unknown Requester";
                var durationInfo = trackItem.Track.Duration.FormatPlayerTime();

                queueListBuilder.AppendLine($"   └ {requesterInfo} | `{durationInfo}`");
            }

            if (queueListBuilder.Length > 0)
                container.WithTextDisplay(new TextDisplayBuilder(queueListBuilder.ToString()));

            container.WithSeparator();

            if (totalPages > 1)
                container.WithActionRow(new ActionRowBuilder().WithComponents([
                    new ButtonBuilder("◀ Previous",
                            $"queue_page_action:{requesterId}:{interactionMessageId}:{currentPage}:prev",
                            ButtonStyle.Secondary)
                        .WithDisabled(currentPage == 1),
                    new ButtonBuilder("Next ▶",
                            $"queue_page_action:{requesterId}:{interactionMessageId}:{currentPage}:next",
                            ButtonStyle.Secondary)
                        .WithDisabled(currentPage == totalPages)
                ]));

            var loopStatus = player.RepeatMode switch
            {
                TrackRepeatMode.Queue => "🔁 Looping Queue",
                TrackRepeatMode.Track => "🔂 Looping Track",
                _ => "➡️ Loop Disabled"
            };
            var totalSongsInQueueSystem = (player.CurrentTrack != null ? 1 : 0) + queueCount;

            container.WithTextDisplay(
                new TextDisplayBuilder(
                    $"Page {currentPage}/{totalPages} • {totalSongsInQueueSystem} Song(s) • {loopStatus}"));
        }
        else
        {
            var loopStatus = player.RepeatMode == TrackRepeatMode.Track ? "🔂 Looping Track" : "➡️ Loop Disabled";
            container.WithTextDisplay(new TextDisplayBuilder($"Queue is empty • {loopStatus}"));
        }

        return (new ComponentBuilderV2().WithContainer(container).Build(), null);
    }

    public static MessageComponent BuildNowPlayingDisplay(CustomPlayer player, ulong guildId, int maxVolumePercent)
    {
        var currentTrack = player.CurrentTrack;
        var queue = player.Queue;
        var container = new ContainerBuilder();

        if (currentTrack != null)
        {
            var titleAndAuthor =
                $"## {currentTrack.Title.AsMarkdownLink(currentTrack.Uri?.ToString())}\nby {currentTrack.Author}";

            if (currentTrack.ArtworkUri != null)
                container.WithSection(new SectionBuilder()
                    .AddComponent(new TextDisplayBuilder(titleAndAuthor))
                    .WithAccessory(new ThumbnailBuilder
                    {
                        Media = new UnfurledMediaItemProperties { Url = currentTrack.ArtworkUri.ToString() },
                        Size = ThumbnailSize.Medium
                    }));
            else
                container.WithTextDisplay(new TextDisplayBuilder(titleAndAuthor));

            var customItem = player.CurrentItem?.As<CustomTrackQueueItem>();
            if (customItem != null)
                container.WithTextDisplay(new TextDisplayBuilder($"Added by: **<@{customItem.RequesterId}>**"));

            if (player.Position?.Position != null)
            {
                var position = player.Position.Value.Position;
                var progressBar = MusicUtils.CreateProgressBar(position, currentTrack.Duration, 18);
                var currentTime = position.FormatPlayerTime();
                var totalTime = currentTrack.Duration.FormatPlayerTime();
                container.WithTextDisplay(new TextDisplayBuilder($"`{currentTime}` {progressBar} `{totalTime}`"));
            }
        }
        else
        {
            container.WithTextDisplay(new TextDisplayBuilder(
                "**No song currently playing**\nUse `/play` to add songs."));
        }

        if (currentTrack != null)
            container.WithSeparator(new SeparatorBuilder().WithSpacing(SeparatorSpacingSize.Small)
                .WithIsDivider(false));

        var controlsDisabled = currentTrack == null;
        var currentVolumePercent = (int)(player.Volume * 100);

        var loopEmoji = player.RepeatMode switch
        {
            TrackRepeatMode.Track => Emoji.Parse("🔂"),
            TrackRepeatMode.Queue => Emoji.Parse("🔁"),
            _ => Emoji.Parse("➡️")
        };

        var loopLabel = player.RepeatMode switch
        {
            TrackRepeatMode.Track => "Loop: Track",
            TrackRepeatMode.Queue => "Loop: Queue",
            _ => "Loop: Off"
        };

        // --- Single Control Row: Stop | Prev | Pause/Resume | Skip | Overflow ---
        var controlRow = new ActionRowBuilder()
            .WithButton(null, $"{NpCustomIdPrefix}:{guildId}:stop", ButtonStyle.Danger,
                Emoji.Parse("⏹️"), disabled: controlsDisabled)
            .WithButton(null, $"{NpCustomIdPrefix}:{guildId}:prev_restart", ButtonStyle.Primary,
                Emoji.Parse("⏮️"), disabled: controlsDisabled)
            .WithButton(null, $"{NpCustomIdPrefix}:{guildId}:pause_resume",
                player.State == PlayerState.Paused ? ButtonStyle.Success : ButtonStyle.Primary,
                player.State == PlayerState.Paused ? Emoji.Parse("▶️") : Emoji.Parse("⏸️"),
                disabled: controlsDisabled)
            .WithButton(null, $"{NpCustomIdPrefix}:{guildId}:skip", ButtonStyle.Primary,
                Emoji.Parse("⏭️"), disabled: controlsDisabled)
            .WithOverflowMenu(menu =>
            {
                menu.WithGroup(group => group
                    .WithLabel("Controls")
                    .WithMenuActionItem(loopLabel, $"{NpCustomIdPrefix}:{guildId}:loop",
                        emote: loopEmoji, isDisabled: controlsDisabled)
                    .WithMenuActionItem("Volume Down (-10%)", $"{NpCustomIdPrefix}:{guildId}:vol_down",
                        emote: Emoji.Parse("🔉"), isDisabled: controlsDisabled || currentVolumePercent <= 0)
                    .WithMenuActionItem("Volume Up (+10%)", $"{NpCustomIdPrefix}:{guildId}:vol_up",
                        emote: Emoji.Parse("🔊"),
                        isDisabled: controlsDisabled || currentVolumePercent >= maxVolumePercent)
                    .WithMenuActionItem("Save to Playlist", $"{NpCustomIdPrefix}:{guildId}:add_to_playlist",
                        emote: Emoji.Parse("💟"), isDisabled: controlsDisabled));

                menu.WithGroup(group =>
                {
                    group.WithLabel("Track");
                    group.WithMenuActionItem("View Queue", $"{NpCustomIdPrefix}:{guildId}:view_queue",
                        emote: Emoji.Parse("📜"), isDisabled: controlsDisabled && queue.IsEmpty);
                    if (currentTrack?.Uri is { IsAbsoluteUri: true } trackUri &&
                        (trackUri.Scheme == Uri.UriSchemeHttp || trackUri.Scheme == Uri.UriSchemeHttps))
                    {
                        var url = trackUri.AbsoluteUri;
                        if (url.Length <= 512)
                            group.WithMenuActionItem(MenuActionItemBuilder.CreateLinkItem(
                                "Open Source", url, Emoji.Parse("🔗")));
                    }
                });
            });

        container.WithActionRow(controlRow);

        // --- Optional Collapsed Queue Preview ---
        if (!queue.IsEmpty)
        {
            var previewBuilder = new StringBuilder();
            var queueCount = queue.Count;
            var previewCount = Math.Min(UpNextPreviewCount, queueCount);
            string? firstTrackTitle = null;
            for (var i = 0; i < previewCount; i++)
            {
                ITrackQueueItem item;
                try
                {
                    item = queue[i];
                }
                catch (ArgumentOutOfRangeException)
                {
                    break;
                }

                var track = item.Track;
                if (track is null) continue;
                firstTrackTitle ??= track.Title;
                previewBuilder.AppendLine(
                    $"**{i + 1}.** {track.Title.Truncate(60).AsMarkdownLink(track.Uri?.ToString())} `{track.Duration.FormatPlayerTime()}`");
            }

            if (queueCount > previewCount)
                previewBuilder.Append($"*...and {queueCount - previewCount} more track(s).*");

            if (previewBuilder.Length > 0)
                container.WithCollapsible(collapsible => collapsible.AddItem(
                    $"Up Next ({queueCount})",
                    [new TextDisplayBuilder(previewBuilder.ToString().TrimEnd())],
                    firstTrackTitle?.Truncate(100),
                    false));
        }

        // --- Footer Text ---
        var footerText = new StringBuilder();
        footerText.Append(queue.IsEmpty ? "Queue is empty" : $"{queue.Count} in queue");

        switch (player.RepeatMode)
        {
            case TrackRepeatMode.Track:
                footerText.Append(" | 🔂 Looping Track");
                break;
            case TrackRepeatMode.Queue:
                footerText.Append(" | 🔁 Looping Queue");
                break;
        }

        footerText.Append($" | Vol: {currentVolumePercent}%");

        container.WithSeparator(new SeparatorBuilder().WithSpacing(SeparatorSpacingSize.Small)
            .WithIsDivider(false));
        container.WithTextDisplay(new TextDisplayBuilder(footerText.ToString()));

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    public static MessageComponent BuildAddToPlaylistMenu(List<PlaylistSummary> playlists, string songTitle)
    {
        var container = new ContainerBuilder()
            .WithTextDisplay(new TextDisplayBuilder("## Add to Playlist"))
            .WithTextDisplay(new TextDisplayBuilder(
                $"Select a playlist to add **{songTitle.Truncate(50)}** to:"));

        if (playlists.Count > 0)
        {
            var options = playlists.Select(p => new SelectMenuOptionBuilder()
                .WithLabel(p.Name.Truncate(50))
                .WithValue(p.Id.ToString())
                .WithDescription($"{p.SongCount} songs")
            ).Take(25).ToList();

            container.WithActionRow(new ActionRowBuilder()
                .WithSelectMenu(new SelectMenuBuilder()
                    .WithCustomId("np:playlist:select")
                    .WithPlaceholder("Select a playlist...")
                    .WithOptions(options)
                ));
        }
        else
        {
            container.WithTextDisplay(new TextDisplayBuilder("*You don't have any playlists yet.*"));
        }

        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Create New Playlist", "np:playlist:create", ButtonStyle.Secondary, new Emoji("➕"))
        );

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    public static MessageComponent BuildAddToPlaylistSuccess(string songTitle, string playlistName)
    {
        var container = new ContainerBuilder()
            .WithAccentColor(Color.Green)
            .WithTextDisplay(
                new TextDisplayBuilder(
                    $"✅ Added **{songTitle.Truncate(50)}** to **{playlistName}**!"));
        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    public static MessageComponent BuildLyricsPage(GeniusSong song, List<string> lyricsChunks,
        int currentPage)
    {
        var totalPages = lyricsChunks.Count;
        currentPage = Math.Clamp(currentPage, 0, totalPages - 1);

        var accentColor = Color.Blue;
        if (!string.IsNullOrEmpty(song.SongArtPrimaryColor))
        {
            var hexColor = song.SongArtPrimaryColor.Replace("#", "");
            if (uint.TryParse(hexColor, NumberStyles.HexNumber, null, out var colorValue))
                accentColor = new Color(colorValue);
        }

        var container = new ContainerBuilder()
            .WithAccentColor(accentColor);

        var headerText = $"# 🎶 {song.FullTitle.Truncate(250)}";
        var subHeaderText = $"*by {song.ArtistNames}*";

        if (!string.IsNullOrEmpty(song.SongArtImageThumbnailUrl))
            container.WithSection(new SectionBuilder()
                .AddComponent(new TextDisplayBuilder(headerText))
                .AddComponent(new TextDisplayBuilder(subHeaderText))
                .WithAccessory(new ThumbnailBuilder
                {
                    Media = new UnfurledMediaItemProperties { Url = song.SongArtImageThumbnailUrl },
                    Size = ThumbnailSize.Small
                }));
        else
            container
                .WithTextDisplay(new TextDisplayBuilder(headerText))
                .WithTextDisplay(new TextDisplayBuilder(subHeaderText));

        container
            .WithSeparator()
            .WithTextDisplay(new TextDisplayBuilder(lyricsChunks.ElementAtOrDefault(currentPage) ??
                                                    "Lyrics page out of bounds."));

        if (totalPages > 1)
        {
            container.WithSeparator();
            container.WithTextDisplay(new TextDisplayBuilder($"Page {currentPage + 1}/{totalPages}"));
        }

        var buttons = new List<ButtonBuilder>();

        if (totalPages > 1)
        {
            buttons.Add(new ButtonBuilder("Previous", $"{LyricsPageButtonPrefix}:{song.Id}:{currentPage}:prev",
                    ButtonStyle.Secondary)
                .WithEmote(new Emoji("◀️"))
                .WithDisabled(currentPage == 0));

            buttons.Add(new ButtonBuilder("Next", $"{LyricsPageButtonPrefix}:{song.Id}:{currentPage}:next",
                    ButtonStyle.Secondary)
                .WithEmote(new Emoji("▶️"))
                .WithDisabled(currentPage == totalPages - 1));
        }

        if (!string.IsNullOrEmpty(song.Url))
            buttons.Add(new ButtonBuilder("View on Genius", style: ButtonStyle.Link, url: song.Url));

        if (buttons.Count > 0)
            container.WithActionRow(new ActionRowBuilder().WithComponents(buttons));

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    public static MessageComponent BuildWrappedComponents(
        List<TrackPlayCount> allTracks,
        int page,
        ulong targetUserId,
        string title,
        string? iconUrl)
    {
        var totalItems = allTracks.Count;
        var totalPages = (int)Math.Ceiling((double)totalItems / WrappedItemsPerPage);
        if (totalPages == 0) totalPages = 1;
        var currentPage = Math.Clamp(page, 1, totalPages);

        var container = new ContainerBuilder();

        if (!string.IsNullOrEmpty(iconUrl))
            container.WithSection(new SectionBuilder()
                .AddComponent(new TextDisplayBuilder($"# {title}"))
                .AddComponent(new TextDisplayBuilder($"**Top Songs** • {totalItems} Total"))
                .WithAccessory(new ThumbnailBuilder
                {
                    Media = new UnfurledMediaItemProperties { Url = iconUrl },
                    Size = ThumbnailSize.Small
                }));
        else
            container
                .WithTextDisplay(new TextDisplayBuilder($"# {title}"))
                .WithTextDisplay(new TextDisplayBuilder($"**Top Songs** • {totalItems} Total"));

        container.WithSeparator();

        if (totalItems == 0)
        {
            container.WithTextDisplay(new TextDisplayBuilder("No play history found."));
            return new ComponentBuilderV2().WithContainer(container).Build();
        }

        var pageStartIndex = (currentPage - 1) * WrappedItemsPerPage;
        var tracksOnPage = allTracks
            .Skip(pageStartIndex)
            .Take(WrappedItemsPerPage)
            .ToList();

        var expandedCount = Math.Min(WrappedExpandedCount, tracksOnPage.Count);
        for (var i = 0; i < expandedCount; i++)
        {
            var item = tracksOnPage[i];
            var rank = pageStartIndex + i + 1;
            var duration = TimeSpan.FromSeconds(item.Track.Duration).FormatPlayerTime();

            var section = new SectionBuilder()
                .AddComponent(new TextDisplayBuilder(
                    $"**#{rank}** {item.Track.Title.Truncate(80).AsMarkdownLink(item.Track.Uri)}"))
                .AddComponent(new TextDisplayBuilder(
                    $"**Artist:** {item.Track.Artist?.Truncate(50) ?? "Unknown"}"))
                .AddComponent(new TextDisplayBuilder($"**Plays:** {item.Count} • **Duration:** {duration}"));

            if (!string.IsNullOrEmpty(item.Track.ThumbnailUrl))
            {
                section.WithAccessory(new ThumbnailBuilder
                {
                    Media = new UnfurledMediaItemProperties { Url = item.Track.ThumbnailUrl },
                    Size = ThumbnailSize.Medium
                });
                container.WithSection(section);
            }
            else
            {
                foreach (var component in section.Components)
                    if (component is TextDisplayBuilder textBuilder)
                        container.WithTextDisplay(textBuilder);
            }
        }

        if (tracksOnPage.Count > expandedCount)
        {
            var restBuilder = new StringBuilder();
            for (var i = expandedCount; i < tracksOnPage.Count; i++)
            {
                var item = tracksOnPage[i];
                var rank = pageStartIndex + i + 1;
                var duration = TimeSpan.FromSeconds(item.Track.Duration).FormatPlayerTime();
                restBuilder.AppendLine(
                    $"**#{rank}** {item.Track.Title.Truncate(70).AsMarkdownLink(item.Track.Uri)} — {item.Track.Artist?.Truncate(40) ?? "Unknown"} • {item.Count} plays (`{duration}`)");
            }

            var firstRank = pageStartIndex + expandedCount + 1;
            var lastRank = pageStartIndex + tracksOnPage.Count;
            var rangeLabel = firstRank == lastRank
                ? $"Track #{firstRank}"
                : $"More Tracks (#{firstRank}–#{lastRank})";

            container.WithCollapsible(collapsible => collapsible.AddItem(
                rangeLabel,
                [new TextDisplayBuilder(restBuilder.ToString().TrimEnd())],
                $"{tracksOnPage.Count - expandedCount} more track(s)",
                false));
        }
        else
        {
            container.WithSeparator();
        }

        container.WithTextDisplay(
            new TextDisplayBuilder($"Page {currentPage}/{totalPages} • {DateTime.UtcNow.GetLongDateTime()}"));

        if (totalPages > 1)
            container.WithActionRow(new ActionRowBuilder().WithComponents([
                new ButtonBuilder("◀ Previous", $"wrapped:{targetUserId}:{currentPage - 1}",
                        ButtonStyle.Secondary)
                    .WithDisabled(currentPage <= 1),
                new ButtonBuilder("Next ▶", $"wrapped:{targetUserId}:{currentPage + 1}",
                        ButtonStyle.Secondary)
                    .WithDisabled(currentPage >= totalPages)
            ]));

        return new ComponentBuilderV2().WithContainer(container).Build();
    }
}