using Assistant.Net.Services.Data;
using Assistant.Net.Utilities;
using Discord.WebSocket;
using Lavalink4NET.InactivityTracking.Players;
using Lavalink4NET.InactivityTracking.Trackers;
using Lavalink4NET.Players;
using Lavalink4NET.Players.Queued;
using Lavalink4NET.Protocol.Payloads.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Music.Logic;

public sealed class CustomPlayer(IPlayerProperties<CustomPlayer, CustomPlayerOptions> properties)
    : QueuedLavalinkPlayer(properties), IInactivityPlayerListener
{
    private const string StatusPrefix = "▶️ ";
    private static readonly TimeSpan HistoryRecordThreshold = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StatusDebounceInterval = TimeSpan.FromSeconds(10);

    private readonly MusicHistoryService _historyService =
        properties.ServiceProvider!.GetRequiredService<MusicHistoryService>();

    private readonly ILogger<CustomPlayer> _logger = properties.Logger;
    private readonly DiscordSocketClient _socketClient = properties.Options.Value.SocketClient;
    private readonly SemaphoreSlim _statusUpdateGate = new(1, 1);
    private DateTimeOffset _lastStatusUpdate = DateTimeOffset.MinValue;

    private CancellationTokenSource? _statusUpdateCts;

    public ValueTask NotifyPlayerActiveAsync(PlayerTrackingState trackingState,
        CancellationToken cancellationToken = default)
        => default;

    public ValueTask NotifyPlayerTrackedAsync(PlayerTrackingState trackingState,
        CancellationToken cancellationToken = default)
        => default;

    public async ValueTask NotifyPlayerInactiveAsync(PlayerTrackingState trackingState,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("[Player:{GuildId}] Player is inactive. Disconnecting.", GuildId);
        await DisconnectAsync(cancellationToken).ConfigureAwait(false);
    }

    public new async ValueTask DisconnectAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogTrace("[Player:{GuildId}] Disconnecting. Attempting to clear VC status.", GuildId);
        await SetVoiceChannelStatusAsync(string.Empty, true).ConfigureAwait(false);
        await base.DisconnectAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async ValueTask NotifyTrackStartedAsync(ITrackQueueItem queueItem,
        CancellationToken cancellationToken = default)
    {
        await base.NotifyTrackStartedAsync(queueItem, cancellationToken).ConfigureAwait(false);

        if (queueItem.Track != null && queueItem.Track.Duration >= HistoryRecordThreshold)
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(HistoryRecordThreshold, CancellationToken.None).ConfigureAwait(false);
                    if (Equals(CurrentItem, queueItem) && State == PlayerState.Playing)
                        await _historyService.AddSongToHistoryAsync(GuildId, queueItem).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error recording history for Guild {GuildId}", GuildId);
                }
            }, CancellationToken.None);

        _logger.LogInformation("[Player:{GuildId}] Track started: {TrackTitle} ({TrackUri})",
            GuildId, queueItem.Track?.Title, queueItem.Track?.Uri);

        if (queueItem.Track is null) return;

        var rawTitle = queueItem.Track.Title;
        var cleanTitle = rawTitle.RemoveStuffInBrackets().Trim().Truncate(128);
        var statusText = $"{StatusPrefix}{cleanTitle}";

        await SetVoiceChannelStatusAsync(statusText, false).ConfigureAwait(false);
    }

    protected override async ValueTask NotifyTrackEndedAsync(ITrackQueueItem queueItem, TrackEndReason endReason,
        CancellationToken cancellationToken = default)
    {
        await base.NotifyTrackEndedAsync(queueItem, endReason, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("[Player:{GuildId}] Track ended: {TrackTitle} ({TrackUri}). Reason: {Reason}",
            GuildId, queueItem.Track?.Title, queueItem.Track?.Uri, endReason);

        if (Queue.IsEmpty)
        {
            _logger.LogTrace("Resetting VC Status for {GuildId} as queue ended.", GuildId);
            await SetVoiceChannelStatusAsync(string.Empty, true).ConfigureAwait(false);
        }
    }

    private async ValueTask SetVoiceChannelStatusAsync(string status, bool isResetting)
    {
        if (VoiceState.VoiceChannelId is not { } voiceChannelId) return;
        var guild = _socketClient.GetGuild(GuildId);
        var voiceChannel = guild?.GetVoiceChannel(voiceChannelId);
        if (voiceChannel is null) return;

        await _statusUpdateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var currentStatus = voiceChannel.Status ?? string.Empty;
            if (!string.IsNullOrEmpty(currentStatus) && !currentStatus.StartsWith(StatusPrefix) && !isResetting) return;

            if (_statusUpdateCts is { } previous)
            {
                _statusUpdateCts = null;
                using (previous)
                {
                    previous.Cancel();
                }
            }

            var delay = StatusDebounceInterval - (DateTimeOffset.UtcNow - _lastStatusUpdate);
            if (delay <= TimeSpan.Zero || isResetting)
            {
                await PerformStatusUpdateAsync(voiceChannel, status, isResetting).ConfigureAwait(false);
            }
            else
            {
                var pending = new CancellationTokenSource();
                _statusUpdateCts = pending;
                _ = UpdateStatusAfterDelayAsync(voiceChannel, status, delay, pending);
            }
        }
        finally
        {
            _statusUpdateGate.Release();
        }
    }

    private async Task UpdateStatusAfterDelayAsync(SocketVoiceChannel voiceChannel, string status, TimeSpan delay,
        CancellationTokenSource pending)
    {
        try
        {
            await Task.Delay(delay, pending.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await _statusUpdateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // A reset or newer update may have replaced this request as its delay elapsed.
            if (!ReferenceEquals(_statusUpdateCts, pending)) return;

            _statusUpdateCts = null;
            pending.Dispose();
            await PerformStatusUpdateAsync(voiceChannel, status, false).ConfigureAwait(false);
        }
        finally
        {
            _statusUpdateGate.Release();
        }
    }

    private async Task PerformStatusUpdateAsync(SocketVoiceChannel voiceChannel, string status, bool isResetting)
    {
        try
        {
            await voiceChannel.SetStatusAsync(status).ConfigureAwait(false);
            _lastStatusUpdate = DateTimeOffset.UtcNow;
            if (!isResetting) _logger.LogTrace("Updated VC Status in #{VCName}: {Status}", voiceChannel.Name, status);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update VC Status in #{VCName}", voiceChannel.Name);
        }
    }
}