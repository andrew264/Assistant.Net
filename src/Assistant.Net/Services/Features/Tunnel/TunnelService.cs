using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Services.Core;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features.Tunnel;

public class TunnelService(
    DiscordSocketClient client,
    TunnelConfigService configService,
    WebhookService webhookService,
    IHttpClientFactory httpClientFactory,
    IUnitOfWorkFactory uowFactory,
    ILogger<TunnelService> logger)
    : IHostedService, IDisposable
{
    private readonly TunnelMessageRelay _relay = new(client, configService, webhookService, httpClientFactory,
        uowFactory, logger);

    private readonly TunnelWorkQueue _workQueue = new(logger);
    private Task? _cleanupTask;

    public void Dispose()
    {
        _workQueue.Dispose();
        GC.SuppressFinalize(this);
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await configService.EnsureLoadedAsync().ConfigureAwait(false);

        client.MessageReceived += HandleMessageReceivedAsync;
        client.MessageUpdated += HandleMessageUpdatedAsync;
        client.MessageDeleted += HandleMessageDeletedAsync;
        client.MessagesBulkDeleted += HandleMessagesBulkDeletedAsync;
        client.ChannelDestroyed += HandleChannelDestroyedAsync;
        client.ThreadDeleted += HandleThreadDeletedAsync;
        configService.TunnelClosed += _workQueue.Close;
        configService.TunnelNoticeRequested += HandleTunnelNoticeRequested;

        _cleanupTask = Task.Run(
            () => TunnelMappingCleanup.RunAsync(uowFactory, logger, _workQueue.StoppingToken), CancellationToken.None);

        logger.LogInformation("TunnelService started and events hooked.");
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        client.MessageReceived -= HandleMessageReceivedAsync;
        client.MessageUpdated -= HandleMessageUpdatedAsync;
        client.MessageDeleted -= HandleMessageDeletedAsync;
        client.MessagesBulkDeleted -= HandleMessagesBulkDeletedAsync;
        client.ChannelDestroyed -= HandleChannelDestroyedAsync;
        client.ThreadDeleted -= HandleThreadDeletedAsync;
        configService.TunnelClosed -= _workQueue.Close;
        configService.TunnelNoticeRequested -= HandleTunnelNoticeRequested;

        await _workQueue.StopAsync().ConfigureAwait(false);

        if (_cleanupTask != null)
            try
            {
                await _cleanupTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

        logger.LogInformation("TunnelService stopped and events unhooked.");
    }

    private void HandleTunnelNoticeRequested(TunnelEntity tunnel, string message, ulong? excludeChannelId)
    {
        _ = Task.Run(() => BroadcastNoticeAsync(tunnel, message, excludeChannelId), CancellationToken.None);
    }

    private async Task BroadcastNoticeAsync(TunnelEntity tunnel, string message, ulong? excludeChannelId)
    {
        var targets = tunnel.Endpoints
            .Where(e => e.IsEnabled && (!excludeChannelId.HasValue || e.ChannelId != excludeChannelId.Value))
            .ToList();

        foreach (var endpoint in targets)
        {
            if (client.GetChannel(endpoint.ChannelId) is not IMessageChannel channel) continue;

            try
            {
                await channel.SendMessageAsync(message, allowedMentions: AllowedMentions.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Tunnel #{TunnelId}: Could not post notice to Channel {ChannelId}.",
                    tunnel.Id, endpoint.ChannelId);
            }
        }
    }

    private Task HandleMessageReceivedAsync(SocketMessage message)
    {
        if (!TunnelConfigService.TryResolveChannelInfo(message.Channel, out var sourceChannel, out _) ||
            sourceChannel == null)
            return Task.CompletedTask;

        if (message.Source is not (MessageSource.User or MessageSource.Bot)) return Task.CompletedTask;
        if (message.Author.IsWebhook) return Task.CompletedTask;

        var tunnels = configService.GetTunnelsForChannel(sourceChannel.Id);
        if (tunnels.Count == 0) return Task.CompletedTask;

        foreach (var tunnel in tunnels)
        {
            if (!tunnel.IsEnabled) continue;
            if (message.Author.IsBot && !tunnel.SyncBotMessages) continue;

            var sourceEndpoint = tunnel.Endpoints.FirstOrDefault(e => e.ChannelId == sourceChannel.Id);
            if (sourceEndpoint is not { IsEnabled: true } || sourceEndpoint.Mode == TunnelEndpointMode.ReceiveOnly)
                continue;

            var targets = tunnel.Endpoints
                .Where(e => e.ChannelId != sourceChannel.Id && e.IsEnabled && e.Mode != TunnelEndpointMode.SendOnly)
                .ToList();

            if (targets.Count == 0) continue;

            var capturedTunnel = tunnel;
            _workQueue.Enqueue(capturedTunnel.Id,
                () => _relay.ProcessIncomingMessageAsync(capturedTunnel, sourceChannel, message, targets));
        }

        return Task.CompletedTask;
    }

    private Task HandleMessageUpdatedAsync(Cacheable<IMessage, ulong> beforeCache, SocketMessage after,
        ISocketMessageChannel channel)
    {
        if (!TunnelConfigService.TryResolveChannelInfo(channel, out var sourceChannel, out _) || sourceChannel == null)
            return Task.CompletedTask;

        if (after.Author.IsWebhook) return Task.CompletedTask;

        var tunnels = configService.GetTunnelsForChannel(sourceChannel.Id);
        if (tunnels.Count == 0) return Task.CompletedTask;

        foreach (var tunnel in tunnels)
        {
            if (!tunnel.IsEnabled) continue;
            if (after.Author.IsBot && !tunnel.SyncBotMessages) continue;

            var sourceEndpoint = tunnel.Endpoints.FirstOrDefault(e => e.ChannelId == sourceChannel.Id);
            if (sourceEndpoint is not { IsEnabled: true } || sourceEndpoint.Mode == TunnelEndpointMode.ReceiveOnly)
                continue;

            var capturedTunnel = tunnel;
            _workQueue.Enqueue(capturedTunnel.Id, () =>
            {
                if (beforeCache is { HasValue: true, Value: var before } &&
                    before.Content == after.Content &&
                    before.Embeds.Count(e => e.Type == EmbedType.Rich) ==
                    after.Embeds.Count(e => e.Type == EmbedType.Rich))
                    return Task.CompletedTask;

                return _relay.ProcessUpdatedMessageAsync(capturedTunnel, after);
            });
        }

        return Task.CompletedTask;
    }

    private Task HandleMessageDeletedAsync(Cacheable<IMessage, ulong> messageCache,
        Cacheable<IMessageChannel, ulong> channelCache)
    {
        var tunnels = configService.GetTunnelsForChannel(channelCache.Id);
        if (tunnels.Count == 0) return Task.CompletedTask;

        foreach (var tunnel in tunnels)
        {
            var capturedTunnel = tunnel;
            _workQueue.Enqueue(capturedTunnel.Id,
                () => _relay.ProcessDeletedMessageAsync(capturedTunnel, messageCache.Id));
        }

        return Task.CompletedTask;
    }

    private Task HandleMessagesBulkDeletedAsync(IReadOnlyCollection<Cacheable<IMessage, ulong>> messageCaches,
        Cacheable<IMessageChannel, ulong> channelCache)
    {
        var tunnels = configService.GetTunnelsForChannel(channelCache.Id);
        if (tunnels.Count == 0) return Task.CompletedTask;

        var messageIds = messageCaches.Select(m => m.Id).ToList();
        foreach (var tunnel in tunnels)
        {
            var capturedTunnel = tunnel;
            _workQueue.Enqueue(capturedTunnel.Id,
                () => _relay.ProcessBulkDeletedMessagesAsync(capturedTunnel, messageIds));
        }

        return Task.CompletedTask;
    }

    private Task HandleChannelDestroyedAsync(SocketChannel channel)
    {
        if (configService.GetTunnelsForChannel(channel.Id).Count == 0)
            return Task.CompletedTask;

        _ = Task.Run(() => configService.RemoveChannelFromAllTunnelsAsync(channel.Id), CancellationToken.None);
        return Task.CompletedTask;
    }

    private Task HandleThreadDeletedAsync(Cacheable<SocketThreadChannel, ulong> threadCache)
    {
        if (configService.GetTunnelsForChannel(threadCache.Id).Count == 0)
            return Task.CompletedTask;

        _ = Task.Run(() => configService.RemoveChannelFromAllTunnelsAsync(threadCache.Id), CancellationToken.None);
        return Task.CompletedTask;
    }
}