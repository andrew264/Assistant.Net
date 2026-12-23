using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Assistant.Net.Options;
using Assistant.Net.Services.Music.Logic;
using Assistant.Net.Utilities;
using Assistant.Net.Utilities.Ui;
using Discord;
using Discord.Net;
using Discord.WebSocket;
using Lavalink4NET.Clients;
using Lavalink4NET.Players;
using Lavalink4NET.Players.Queued;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Assistant.Net.Services.Music;

public class NowPlayingService(
    DiscordSocketClient client,
    MusicService musicService,
    IOptions<MusicOptions> musicOptions,
    ILogger<NowPlayingService> logger)
    : IHostedService, IDisposable
{
    public const string NpCustomIdPrefix = "np";

    private readonly ConcurrentDictionary<ulong, NowPlayingMessageInfo> _activeNowPlayingMessages = new();
    private readonly Lock _lifetimeGate = new();
    private readonly AsyncKeyedLock<ulong> _messageLocks = new();

    private readonly MusicOptions _musicOptions = musicOptions.Value;
    private readonly TimeSpan _updateInterval = TimeSpan.FromSeconds(10);
    private bool _disposed;

    public void Dispose()
    {
        lock (_lifetimeGate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        logger.LogInformation("Disposing NowPlayingService and clearing active messages.");

        foreach (var guildId in _activeNowPlayingMessages.Keys)
        {
            if (!_activeNowPlayingMessages.TryRemove(guildId, out var info)) continue;

            try
            {
                using var source = info.UpdateTaskCts;
                source.Cancel();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error disposing CTS for guild {GuildId}", guildId);
            }
        }

        GC.SuppressFinalize(this);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        musicService.PlayerStopped += OnPlayerStoppedAsync;
        musicService.QueueEmptied += OnQueueEmptiedAsync;

        logger.LogInformation("NowPlayingService started and events hooked.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        musicService.PlayerStopped -= OnPlayerStoppedAsync;
        musicService.QueueEmptied -= OnQueueEmptiedAsync;

        logger.LogInformation("NowPlayingService stopped and events unhooked.");
        return Task.CompletedTask;
    }

    private Task OnPlayerStoppedAsync(ulong guildId)
    {
        logger.LogDebug("[NP Service] Player stopped for guild {GuildId}, ensuring NP message is removed.", guildId);
        return RemoveNowPlayingMessageAsync(guildId);
    }

    private async Task OnQueueEmptiedAsync(ulong guildId, CustomPlayer player)
    {
        using var messageLock = await _messageLocks.AcquireAsync(guildId).ConfigureAwait(false);
        if (player.State == PlayerState.NotPlaying ||
            (player.State == PlayerState.Paused && player.CurrentTrack == null))
        {
            logger.LogDebug(
                "[NP Service] Queue emptied and player not actively playing for guild {GuildId}, ensuring NP message is removed.",
                guildId);
            await RemoveTrackedMessageAsync(guildId, true).ConfigureAwait(false);
        }
    }

    public Task<IUserMessage?> CreateOrReplaceNowPlayingMessageAsync(CustomPlayer player, ITextChannel channel) =>
        CreateOrReplaceNowPlayingMessageAsync(player,
            async components => await channel.SendMessageAsync(components: components, flags: MessageFlags.ComponentsV2)
                .ConfigureAwait(false));

    internal async Task<IUserMessage?> CreateOrReplaceNowPlayingMessageAsync(CustomPlayer player,
        Func<MessageComponent, Task<IUserMessage?>> sendMessageAsync)
    {
        var guildId = player.GuildId;
        using var messageLock = await _messageLocks.AcquireAsync(guildId).ConfigureAwait(false);
        await RemoveTrackedMessageAsync(guildId, true).ConfigureAwait(false);

        var components = MusicUiFactory.BuildNowPlayingDisplay(player, guildId, _musicOptions.MaxPlayerVolumePercent);
        IUserMessage? sentMessage;

        try
        {
            sentMessage = await sendMessageAsync(components).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send Now Playing message for Guild {GuildId}", guildId);
            return null;
        }

        if (sentMessage == null)
        {
            logger.LogWarning("Sent Now Playing message was null for Guild {GuildId}", guildId);
            return null;
        }

        lock (_lifetimeGate)
        {
            if (!_disposed)
            {
                var cts = new CancellationTokenSource();
                var token = cts.Token;
                _activeNowPlayingMessages[guildId] =
                    new NowPlayingMessageInfo(sentMessage.Id, sentMessage, cts, sentMessage.Channel.Id);
                _ = Task.Run(() => GuildNowPlayingUpdateLoopAsync(guildId, token), token);
                logger.LogInformation(
                    "Created Now Playing message {MessageId} for Guild {GuildId} in Channel {ChannelId}.",
                    sentMessage.Id, guildId, sentMessage.Channel.Id);
                return sentMessage;
            }
        }

        try
        {
            await sentMessage.DeleteAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to remove Now Playing message {MessageId} during shutdown.", sentMessage.Id);
        }

        return null;
    }

    public async Task RemoveNowPlayingMessageAsync(ulong guildId, bool deleteDiscordMessage = true)
    {
        using var messageLock = await _messageLocks.AcquireAsync(guildId).ConfigureAwait(false);
        await RemoveTrackedMessageAsync(guildId, deleteDiscordMessage).ConfigureAwait(false);
    }

    private async Task RemoveTrackedMessageAsync(ulong guildId, bool deleteDiscordMessage)
    {
        if (_activeNowPlayingMessages.TryRemove(guildId, out var info))
        {
            using (var source = info.UpdateTaskCts)
            {
                await source.CancelAsync().ConfigureAwait(false);
            }

            switch (deleteDiscordMessage)
            {
                case true when info.MessageInstance != null:
                    try
                    {
                        await info.MessageInstance.DeleteAsync().ConfigureAwait(false);
                        logger.LogInformation("Deleted Now Playing message {MessageId} for Guild {GuildId}.",
                            info.MessageId, guildId);
                    }
                    catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
                    {
                        logger.LogWarning("Now Playing message {MessageId} for Guild {GuildId} was already deleted.",
                            info.MessageId, guildId);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Failed to delete Now Playing message {MessageId} for Guild {GuildId}.",
                            info.MessageId, guildId);
                    }

                    break;
                case true when info.MessageInstance == null:
                {
                    if (client.GetChannel(info.TextChannelId) is ITextChannel textChannel)
                        try
                        {
                            var msg = await textChannel.GetMessageAsync(info.MessageId).ConfigureAwait(false);
                            if (msg != null) await msg.DeleteAsync().ConfigureAwait(false);
                            logger.LogInformation(
                                "Fetched and deleted Now Playing message {MessageId} for Guild {GuildId}.",
                                info.MessageId,
                                guildId);
                        }
                        catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
                        {
                            logger.LogWarning(
                                "Now Playing message {MessageId} (fetched by ID) for Guild {GuildId} was already deleted.",
                                info.MessageId, guildId);
                        }
                        catch (Exception ex)
                        {
                            logger.LogError(ex,
                                "Failed to fetch and delete Now Playing message {MessageId} for Guild {GuildId}.",
                                info.MessageId, guildId);
                        }

                    break;
                }
            }

            logger.LogDebug("Removed Now Playing message info for Guild {GuildId}.", guildId);
        }
    }

    public Task UpdateNowPlayingMessageAsync(ulong guildId, CustomPlayer? playerInstance = null) =>
        UpdateNowPlayingMessageAsync(guildId, playerInstance, CancellationToken.None);

    private async Task UpdateNowPlayingMessageAsync(ulong guildId, CustomPlayer? playerInstance,
        CancellationToken updateLoopToken)
    {
        using var messageLock = await _messageLocks.AcquireAsync(guildId).ConfigureAwait(false);
        if (updateLoopToken.IsCancellationRequested) return;
        if (!_activeNowPlayingMessages.TryGetValue(guildId, out var npInfo)) return;

        if (npInfo.MessageInstance == null)
        {
            logger.LogDebug("NP Message instance for guild {GuildId} is null, attempting to re-fetch or remove.",
                guildId);
            if (client.GetChannel(npInfo.TextChannelId) is ITextChannel textChannel)
            {
                try
                {
                    if (await textChannel.GetMessageAsync(npInfo.MessageId).ConfigureAwait(false) is IUserMessage
                        fetchedMsg)
                    {
                        npInfo.MessageInstance = fetchedMsg;
                    }
                    else
                    {
                        await RemoveTrackedMessageAsync(guildId, false).ConfigureAwait(false);
                        return;
                    }
                }
                catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
                {
                    await RemoveTrackedMessageAsync(guildId, false).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Error re-fetching NP message for guild {guildId}", guildId);
                    return;
                }
            }
            else
            {
                await RemoveTrackedMessageAsync(guildId, false).ConfigureAwait(false);
                return;
            }
        }

        var player = playerInstance;
        if (player == null)
            if (client.GetGuild(guildId)?.GetTextChannel(npInfo.TextChannelId) is ITextChannel tc)
            {
                var (retrievedPlayer, _) = await musicService.GetPlayerAsync(guildId, null, tc,
                    PlayerChannelBehavior.None, MemberVoiceStateBehavior.Ignore).ConfigureAwait(false);
                player = retrievedPlayer;
            }

        if (player == null || player.CurrentTrack == null || player.State == PlayerState.Destroyed)
        {
            await RemoveTrackedMessageAsync(guildId, player == null || player.CurrentTrack == null)
                .ConfigureAwait(false);
            return;
        }

        var previewCount = Math.Min(5, player.Queue.Count);
        var upNextBuilder = new StringBuilder();
        for (var i = 0; i < previewCount; i++)
        {
            ITrackQueueItem item;
            try
            {
                item = player.Queue[i];
            }
            catch (ArgumentOutOfRangeException)
            {
                break;
            }

            if (i > 0) upNextBuilder.Append('|');
            upNextBuilder.Append(item.Track?.Uri?.ToString() ??
                                 item.Track?.Title ?? string.Empty);
        }

        var currentState = new NowPlayingState(
            player.CurrentTrack.Uri?.ToString(),
            player.State,
            player.Position?.Position.TotalSeconds ?? 0d,
            player.Volume,
            player.RepeatMode,
            player.Queue.Count,
            upNextBuilder.ToString()
        );

        if (npInfo.LastState != null && npInfo.LastState.Equals(currentState)) return;

        try
        {
            var components =
                MusicUiFactory.BuildNowPlayingDisplay(player, guildId, _musicOptions.MaxPlayerVolumePercent);
            await npInfo.MessageInstance!.ModifyAsync(props => { props.Components = components; })
                .ConfigureAwait(false);

            npInfo.LastState = currentState;
        }
        catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
        {
            logger.LogWarning("Now Playing message {MessageId} for Guild {GuildId} not found during update. Removing.",
                npInfo.MessageId, guildId);
            await RemoveTrackedMessageAsync(guildId, false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error updating Now Playing message {MessageId} for Guild {GuildId}.",
                npInfo.MessageId, guildId);
        }
    }

    private async Task GuildNowPlayingUpdateLoopAsync(ulong guildId, CancellationToken cancellationToken)
    {
        logger.LogDebug("Starting NP update loop for Guild {GuildId}", guildId);
        while (!cancellationToken.IsCancellationRequested)
            try
            {
                await Task.Delay(_updateInterval, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) break;

                await UpdateNowPlayingMessageAsync(guildId, null, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unhandled exception in GuildNowPlayingUpdateLoopAsync for Guild {GuildId}",
                    guildId);
            }

        logger.LogTrace("Exited NP update loop for Guild {GuildId}", guildId);
    }

    private class NowPlayingMessageInfo(
        ulong messageId,
        IUserMessage? messageInstance,
        CancellationTokenSource updateTaskCts,
        ulong textChannelId)
    {
        public ulong MessageId { get; } = messageId;
        public IUserMessage? MessageInstance { get; set; } = messageInstance;
        public CancellationTokenSource UpdateTaskCts { get; } = updateTaskCts;
        public ulong TextChannelId { get; } = textChannelId;

        public NowPlayingState? LastState { get; set; }
    }

    private record NowPlayingState(
        string? TrackUri,
        PlayerState PlayerState,
        double PositionSeconds,
        float Volume,
        TrackRepeatMode RepeatMode,
        int QueueCount,
        string UpNextPreviewKey
    );
}