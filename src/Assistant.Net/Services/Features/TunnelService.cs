using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Services.Core;
using Assistant.Net.Utilities;
using Discord;
using Discord.Net;
using Discord.WebSocket;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features;

public partial class TunnelService(
    DiscordSocketClient client,
    TunnelConfigService configService,
    WebhookService webhookService,
    IHttpClientFactory httpClientFactory,
    IUnitOfWorkFactory uowFactory,
    ILogger<TunnelService> logger)
    : IHostedService, IDisposable
{
    private const ulong FreeTierMaxUploadBytes = 20UL * 1024 * 1024;
    private const int ConsecutiveFailureThreshold = 3;
    private static readonly TimeSpan MappingRetention = TimeSpan.FromDays(30);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(12);
    private readonly ConcurrentDictionary<(int TunnelId, ulong ChannelId), int> _endpointFailureCounts = new();

    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ConcurrentDictionary<int, Channel<Func<Task>>> _tunnelQueues = new();
    private Task? _cleanupTask;

    public void Dispose()
    {
        _shutdownCts.Cancel();
        foreach (var queue in _tunnelQueues.Values)
            queue.Writer.TryComplete();
        _tunnelQueues.Clear();
        _shutdownCts.Dispose();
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
        configService.TunnelClosed += HandleTunnelClosed;
        configService.TunnelNoticeRequested += HandleTunnelNoticeRequested;

        _cleanupTask = Task.Run(() => RunPeriodicCleanupAsync(_shutdownCts.Token), CancellationToken.None);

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
        configService.TunnelClosed -= HandleTunnelClosed;
        configService.TunnelNoticeRequested -= HandleTunnelNoticeRequested;

        await _shutdownCts.CancelAsync().ConfigureAwait(false);
        foreach (var queue in _tunnelQueues.Values)
            queue.Writer.TryComplete();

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

    private void HandleTunnelClosed(int tunnelId)
    {
        if (_tunnelQueues.TryRemove(tunnelId, out var queue))
            queue.Writer.TryComplete();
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
            EnqueueTunnelWork(capturedTunnel.Id,
                () => ProcessIncomingMessageAsync(capturedTunnel, sourceChannel, message, targets));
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
            EnqueueTunnelWork(capturedTunnel.Id, () =>
            {
                if (beforeCache is { HasValue: true, Value: var before } &&
                    before.Content == after.Content &&
                    before.Embeds.Count(e => e.Type == EmbedType.Rich) ==
                    after.Embeds.Count(e => e.Type == EmbedType.Rich))
                    return Task.CompletedTask;

                return ProcessUpdatedMessageAsync(capturedTunnel, after);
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
            EnqueueTunnelWork(capturedTunnel.Id,
                () => ProcessDeletedMessageAsync(capturedTunnel, messageCache.Id));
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
            EnqueueTunnelWork(capturedTunnel.Id,
                () => ProcessBulkDeletedMessagesAsync(capturedTunnel, messageIds));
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

    private async Task ProcessIncomingMessageAsync(
        TunnelEntity tunnel,
        SocketGuildChannel sourceChannel,
        SocketMessage message,
        List<TunnelEndpoint> targets)
    {
        var avatarUrl = (message.Author as IGuildUser)?.GetGuildAvatarUrl(size: 512)
                        ?? message.Author.GetDisplayAvatarUrl(size: 512)
                        ?? message.Author.GetDefaultAvatarUrl();

        var replyContext = await ResolveReplyContextAsync(tunnel.Id, message).ConfigureAwait(false);
        var embeds = ExtractRichEmbeds(message.Embeds);

        var maxLimitAcrossTargets = targets
            .Select(t => Math.Max(client.GetGuild(t.GuildId)?.MaxUploadLimit ?? FreeTierMaxUploadBytes,
                FreeTierMaxUploadBytes))
            .DefaultIfEmpty(FreeTierMaxUploadBytes)
            .Max();

        var (downloadedAttachments, failedAttachments) =
            await DownloadCandidateAttachmentsAsync(message.Attachments, maxLimitAcrossTargets).ConfigureAwait(false);

        var showOriginTag = tunnel.Endpoints.Count > 2;
        var sourceGuildEndpointCount = tunnel.Endpoints.Count(e => e.GuildId == sourceChannel.Guild.Id);

        var sendTasks = targets.Select(target => RelayToSingleTargetAsync(
            tunnel,
            sourceChannel,
            target,
            message,
            avatarUrl,
            replyContext,
            embeds,
            downloadedAttachments,
            failedAttachments,
            showOriginTag,
            sourceGuildEndpointCount)).ToList();

        var results = await Task.WhenAll(sendTasks).ConfigureAwait(false);

        List<TunnelMessageMappingEntity> mappingsToSave = [];
        var now = DateTime.UtcNow;

        foreach (var (endpoint, relayedMessageId) in results)
        {
            if (!relayedMessageId.HasValue) continue;
            mappingsToSave.Add(new TunnelMessageMappingEntity
            {
                TunnelId = tunnel.Id,
                OriginMessageId = message.Id,
                GuildId = endpoint.GuildId,
                ChannelId = endpoint.ChannelId,
                MessageId = relayedMessageId.Value,
                IsOrigin = false,
                CreatedAt = now
            });
        }

        if (mappingsToSave.Count == 0) return;

        mappingsToSave.Add(new TunnelMessageMappingEntity
        {
            TunnelId = tunnel.Id,
            OriginMessageId = message.Id,
            GuildId = sourceChannel.Guild.Id,
            ChannelId = sourceChannel.Id,
            MessageId = message.Id,
            IsOrigin = true,
            CreatedAt = now
        });

        try
        {
            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
            uow.Tunnels.AddMappings(mappingsToSave);
            await uow.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Tunnel #{TunnelId}: Failed to persist message mappings for Message {MessageId}.",
                tunnel.Id, message.Id);
        }
    }

    private async Task<(TunnelEndpoint Endpoint, ulong? RelayedMessageId)> RelayToSingleTargetAsync(
        TunnelEntity tunnel,
        SocketGuildChannel sourceChannel,
        TunnelEndpoint target,
        SocketMessage message,
        string avatarUrl,
        ReplyContext? replyContext,
        Embed[] embeds,
        List<DownloadedAttachment> downloadedAttachments,
        List<IAttachment> failedAttachments,
        bool showOriginTag,
        int sourceGuildEndpointCount)
    {
        var targetChannel = client.GetChannel(target.ChannelId) as SocketGuildChannel;
        if (targetChannel == null)
        {
            await RecordEndpointFailureAsync(tunnel.Id, target, "Target channel or thread is no longer accessible.",
                true).ConfigureAwait(false);
            return (target, null);
        }

        var webhookChannelId = target.ParentChannelId ?? target.ChannelId;
        var threadId = target.ParentChannelId.HasValue ? (ulong?)target.ChannelId : null;

        using var webhookLease = await webhookService.GetOrCreateWebhookClientAsync(webhookChannelId).ConfigureAwait(false);
        if (webhookLease == null)
        {
            await RecordEndpointFailureAsync(tunnel.Id, target,
                "Could not access or create webhook (check Manage Webhooks permission).").ConfigureAwait(false);
            return (target, null);
        }

        var username = BuildWebhookUsername(message.Author, sourceChannel, target.GuildId, showOriginTag,
            sourceGuildEndpointCount);
        var replyHeader = FormatReplyHeader(replyContext, target.ChannelId);

        var maxUploadLimit = Math.Max(targetChannel.Guild.MaxUploadLimit, FreeTierMaxUploadBytes);
        var (uploadable, oversized) = SplitDownloadedByLimit(downloadedAttachments, failedAttachments, maxUploadLimit);

        var content = BuildFinalContent(replyHeader, message.Content, oversized, message.Stickers);
        if (string.IsNullOrWhiteSpace(content) && uploadable.Count == 0 && embeds.Length == 0)
            return (target, null);

        List<FileAttachment> fileAttachments = [];
        try
        {
            foreach (var item in uploadable)
                fileAttachments.Add(new FileAttachment(
                    new MemoryStream(item.Data, false),
                    item.Filename,
                    item.Description,
                    item.IsSpoiler));

            ulong relayedMsgId;
            if (fileAttachments.Count > 0)
            {
                try
                {
                    relayedMsgId = await webhookLease.Client.SendFilesAsync(
                        fileAttachments,
                        content,
                        embeds: embeds,
                        username: username,
                        avatarUrl: avatarUrl,
                        allowedMentions: AllowedMentions.None,
                        threadId: threadId
                    ).ConfigureAwait(false);
                }
                catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.RequestEntityTooLarge)
                {
                    logger.LogWarning(ex,
                        "Tunnel #{TunnelId}: Payload exceeded upload limit for Guild {GuildId}. Falling back to attachment URLs.",
                        tunnel.Id, target.GuildId);

                    var fallbackContent =
                        BuildFinalContent(replyHeader, message.Content, message.Attachments, message.Stickers);
                    if (string.IsNullOrWhiteSpace(fallbackContent) && embeds.Length == 0)
                        return (target, null);

                    relayedMsgId = await webhookLease.Client.SendMessageAsync(
                        fallbackContent,
                        embeds: embeds,
                        username: username,
                        avatarUrl: avatarUrl,
                        allowedMentions: AllowedMentions.None,
                        threadId: threadId
                    ).ConfigureAwait(false);
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(content) && embeds.Length == 0 && message.Attachments.Count > 0)
                    content = BuildFinalContent(replyHeader, message.Content, message.Attachments, message.Stickers);

                if (string.IsNullOrWhiteSpace(content) && embeds.Length == 0)
                    return (target, null);

                relayedMsgId = await webhookLease.Client.SendMessageAsync(
                    content,
                    embeds: embeds,
                    username: username,
                    avatarUrl: avatarUrl,
                    allowedMentions: AllowedMentions.None,
                    threadId: threadId
                ).ConfigureAwait(false);
            }

            _endpointFailureCounts.TryRemove((tunnel.Id, target.ChannelId), out _);
            return (target, relayedMsgId);
        }
        catch (HttpException ex) when (ex.HttpCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            webhookService.InvalidateCache(webhookChannelId);
            var reason = ex.HttpCode == HttpStatusCode.Forbidden
                ? "Missing permissions to deliver messages via webhook."
                : "Target channel, thread, or webhook no longer exists.";
            await RecordEndpointFailureAsync(tunnel.Id, target, reason, true).ConfigureAwait(false);
            return (target, null);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Tunnel #{TunnelId}: Failed to relay message {MessageId} to Channel {ChannelId}.",
                tunnel.Id, message.Id, target.ChannelId);
            await RecordEndpointFailureAsync(tunnel.Id, target,
                "Repeated delivery failures.").ConfigureAwait(false);
            return (target, null);
        }
        finally
        {
            AttachmentUtils.DisposeFileAttachments(fileAttachments);
        }
    }

    private async Task ProcessUpdatedMessageAsync(TunnelEntity tunnel, SocketMessage after)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var relayedMappings = await uow.Tunnels.GetRelayedByOriginAsync(tunnel.Id, after.Id).ConfigureAwait(false);
        if (relayedMappings.Count == 0) return;

        var replyContext = await ResolveReplyContextAsync(tunnel.Id, after).ConfigureAwait(false);
        var embeds = ExtractRichEmbeds(after.Embeds);
        var endpointsByChannel = tunnel.Endpoints.ToDictionary(e => e.ChannelId);
        var anyRemoved = false;

        foreach (var mapping in relayedMappings)
        {
            endpointsByChannel.TryGetValue(mapping.ChannelId, out var endpoint);
            var webhookChannelId = endpoint?.ParentChannelId ?? mapping.ChannelId;
            var threadId = endpoint?.ParentChannelId.HasValue == true ? (ulong?)mapping.ChannelId : null;

            using var webhookLease = await webhookService.GetOrCreateWebhookClientAsync(webhookChannelId)
                .ConfigureAwait(false);
            if (webhookLease == null) continue;

            var replyHeader = FormatReplyHeader(replyContext, mapping.ChannelId);
            var maxUploadLimit = Math.Max(
                client.GetGuild(mapping.GuildId)?.MaxUploadLimit ?? FreeTierMaxUploadBytes,
                FreeTierMaxUploadBytes);
            var (_, oversized) = SplitAttachmentsByLimit(after.Attachments, maxUploadLimit);

            var content = BuildFinalContent(replyHeader, after.Content, oversized, after.Stickers);
            if (string.IsNullOrWhiteSpace(content) && embeds.Length == 0 && after.Attachments.Count == 0)
                continue;

            try
            {
                await webhookLease.Client.ModifyMessageAsync(mapping.MessageId, props =>
                {
                    props.Content = content ?? string.Empty;
                    props.Embeds = embeds;
                    props.AllowedMentions = AllowedMentions.None;
                }, threadId: threadId).ConfigureAwait(false);
            }
            catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
            {
                uow.Tunnels.RemoveMapping(mapping);
                anyRemoved = true;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Tunnel #{TunnelId}: Failed to modify relayed message {TargetMessageId}.",
                    tunnel.Id, mapping.MessageId);
            }
        }

        if (anyRemoved)
            await uow.SaveChangesAsync().ConfigureAwait(false);
    }

    private async Task ProcessDeletedMessageAsync(TunnelEntity tunnel, ulong sourceMessageId)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var groupRows = await uow.Tunnels.GetGroupByOriginAsync(tunnel.Id, sourceMessageId).ConfigureAwait(false);
        if (groupRows.Count == 0) return;

        var endpointsByChannel = tunnel.Endpoints.ToDictionary(e => e.ChannelId);

        foreach (var row in groupRows.Where(r => !r.IsOrigin))
        {
            endpointsByChannel.TryGetValue(row.ChannelId, out var endpoint);
            var webhookChannelId = endpoint?.ParentChannelId ?? row.ChannelId;
            var threadId = endpoint?.ParentChannelId.HasValue == true ? (ulong?)row.ChannelId : null;

            using var webhookLease = await webhookService.GetOrCreateWebhookClientAsync(webhookChannelId)
                .ConfigureAwait(false);
            if (webhookLease == null) continue;

            try
            {
                await webhookLease.Client.DeleteMessageAsync(row.MessageId, threadId: threadId).ConfigureAwait(false);
            }
            catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
            {
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Tunnel #{TunnelId}: Failed to delete relayed message {TargetMessageId}.",
                    tunnel.Id, row.MessageId);
            }
        }

        uow.Tunnels.RemoveMappings(groupRows);
        await uow.SaveChangesAsync().ConfigureAwait(false);
    }

    private async Task ProcessBulkDeletedMessagesAsync(TunnelEntity tunnel, List<ulong> sourceMessageIds)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var groupRows = await uow.Tunnels.GetGroupsByOriginsAsync(tunnel.Id, sourceMessageIds).ConfigureAwait(false);
        if (groupRows.Count == 0) return;

        var endpointsByChannel = tunnel.Endpoints.ToDictionary(e => e.ChannelId);

        foreach (var row in groupRows.Where(r => !r.IsOrigin))
        {
            endpointsByChannel.TryGetValue(row.ChannelId, out var endpoint);
            var webhookChannelId = endpoint?.ParentChannelId ?? row.ChannelId;
            var threadId = endpoint?.ParentChannelId.HasValue == true ? (ulong?)row.ChannelId : null;

            using var webhookLease = await webhookService.GetOrCreateWebhookClientAsync(webhookChannelId)
                .ConfigureAwait(false);
            if (webhookLease == null) continue;

            try
            {
                await webhookLease.Client.DeleteMessageAsync(row.MessageId, threadId: threadId).ConfigureAwait(false);
            }
            catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
            {
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Tunnel #{TunnelId}: Failed to delete relayed message {TargetMessageId} during bulk delete.",
                    tunnel.Id, row.MessageId);
            }
        }

        uow.Tunnels.RemoveMappings(groupRows);
        await uow.SaveChangesAsync().ConfigureAwait(false);
    }

    private async Task RecordEndpointFailureAsync(int tunnelId, TunnelEndpoint endpoint, string reason,
        bool immediate = false)
    {
        var key = (tunnelId, endpoint.ChannelId);
        var count = _endpointFailureCounts.AddOrUpdate(key, 1, (_, c) => c + 1);
        if (!immediate && count < ConsecutiveFailureThreshold) return;

        _endpointFailureCounts.TryRemove(key, out _);
        await configService.DisableEndpointDueToErrorAsync(tunnelId, endpoint.ChannelId, reason).ConfigureAwait(false);
    }

    private async Task<ReplyContext?> ResolveReplyContextAsync(int tunnelId, SocketMessage message)
    {
        if (message.Reference is not { MessageId.IsSpecified: true })
            return null;

        var refMessageId = message.Reference.MessageId.Value;
        IMessage? referencedMessage = (message as SocketUserMessage)?.ReferencedMessage;

        if (referencedMessage == null)
            try
            {
                referencedMessage = await message.Channel.GetMessageAsync(refMessageId).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Tunnel #{TunnelId}: Could not fetch referenced message {RefMessageId}.",
                    tunnelId, refMessageId);
            }

        var refAuthorName = referencedMessage != null
            ? (referencedMessage.Author as SocketGuildUser)?.DisplayName ??
              referencedMessage.Author.GlobalName ??
              referencedMessage.Author.Username
            : "Unknown";

        var snippet = !string.IsNullOrWhiteSpace(referencedMessage?.Content)
            ? referencedMessage.Content.Replace('\n', ' ').Truncate(80)
            : referencedMessage?.Attachments.Count > 0
                ? "[Attachment]"
                : referencedMessage?.Stickers.Count > 0
                    ? "[Sticker]"
                    : null;

        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var groupRows = await uow.Tunnels.GetGroupByAnyMessageIdAsync(tunnelId, refMessageId).ConfigureAwait(false);
        var byChannel = groupRows
            .GroupBy(r => r.ChannelId)
            .ToDictionary(g => g.Key, g => g.First());

        if (byChannel.Count == 0 && referencedMessage == null)
            return null;

        return new ReplyContext(refAuthorName, snippet, byChannel);
    }

    private static string? FormatReplyHeader(ReplyContext? context, ulong targetChannelId)
    {
        if (context == null) return null;

        if (context.GroupByChannel.TryGetValue(targetChannelId, out var targetRef))
        {
            var jumpUrl =
                $"https://discord.com/channels/{targetRef.GuildId}/{targetRef.ChannelId}/{targetRef.MessageId}";
            return context.Snippet != null
                ? $"> Replying to [**{context.AuthorName}**]({jumpUrl}): {context.Snippet}"
                : $"> Replying to [**{context.AuthorName}**]({jumpUrl})";
        }

        return context.Snippet != null
            ? $"> Replying to **{context.AuthorName}**: {context.Snippet}"
            : $"> Replying to **{context.AuthorName}**";
    }

    private async Task<(List<DownloadedAttachment> Downloaded, List<IAttachment> FailedOrOversized)>
        DownloadCandidateAttachmentsAsync(IReadOnlyCollection<IAttachment> attachments, ulong maxUploadLimit)
    {
        List<DownloadedAttachment> downloaded = [];
        List<IAttachment> fallbackLinks = [];

        if (attachments.Count == 0) return (downloaded, fallbackLinks);

        using var httpClient = httpClientFactory.CreateClient("AttachmentDownloader");

        foreach (var att in attachments)
        {
            if ((ulong)att.Size > maxUploadLimit)
            {
                fallbackLinks.Add(att);
                continue;
            }

            try
            {
                var bytes = await httpClient.GetByteArrayAsync(att.Url).ConfigureAwait(false);
                downloaded.Add(new DownloadedAttachment(att, att.Filename, att.Description, att.IsSpoiler(), bytes,
                    (ulong)bytes.Length));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to download attachment {Filename} ({Url}); falling back to URL.",
                    att.Filename, att.Url);
                fallbackLinks.Add(att);
            }
        }

        return (downloaded, fallbackLinks);
    }

    private static (List<DownloadedAttachment> Uploadable, List<IAttachment> Oversized) SplitDownloadedByLimit(
        List<DownloadedAttachment> downloaded,
        List<IAttachment> alreadyOversized,
        ulong maxUploadLimit)
    {
        List<DownloadedAttachment> uploadable = [];
        List<IAttachment> oversized = [.. alreadyOversized];
        ulong runningBytes = 0;

        foreach (var item in downloaded)
            if (item.Size <= maxUploadLimit && runningBytes + item.Size <= maxUploadLimit)
            {
                uploadable.Add(item);
                runningBytes += item.Size;
            }
            else
            {
                oversized.Add(item.Source);
            }

        return (uploadable, oversized);
    }

    private static (List<IAttachment> Uploadable, List<IAttachment> Oversized) SplitAttachmentsByLimit(
        IReadOnlyCollection<IAttachment> attachments,
        ulong maxUploadLimit)
    {
        List<IAttachment> uploadable = [];
        List<IAttachment> oversized = [];
        ulong runningBytes = 0;

        foreach (var att in attachments)
        {
            var size = (ulong)att.Size;
            if (size <= maxUploadLimit && runningBytes + size <= maxUploadLimit)
            {
                uploadable.Add(att);
                runningBytes += size;
            }
            else
            {
                oversized.Add(att);
            }
        }

        return (uploadable, oversized);
    }

    private static string? BuildFinalContent(
        string? replyHeader,
        string? rawContent,
        IReadOnlyCollection<IAttachment> linkAttachments,
        IReadOnlyCollection<IStickerItem> stickers)
    {
        var header = string.IsNullOrWhiteSpace(replyHeader) ? "" : $"{replyHeader}\n";

        var footerSb = new StringBuilder();
        foreach (var att in linkAttachments)
            footerSb.AppendLine($"Attachment: [{att.Filename}](<{att.Url}>) ({att.Size.ToHumanSize()})");

        foreach (var sticker in stickers)
            footerSb.AppendLine(sticker.Format != StickerFormatType.Lottie
                ? CDN.GetStickerUrl(sticker.Id, sticker.Format)
                : $"Sticker: **{sticker.Name}**");

        var footerText = footerSb.ToString().TrimEnd();
        var hasBody = !string.IsNullOrWhiteSpace(rawContent);
        var footer = footerText.Length > 0
            ? header.Length > 0 || hasBody ? $"\n{footerText}" : footerText
            : "";

        var maxBodyLength = Math.Max(0, DiscordConfig.MaxMessageSize - header.Length - footer.Length);
        var body = string.IsNullOrWhiteSpace(rawContent) || maxBodyLength == 0
            ? ""
            : maxBodyLength <= 3
                ? rawContent[..Math.Min(rawContent.Length, maxBodyLength)]
                : rawContent.Truncate(maxBodyLength);

        var combined = $"{header}{body}{footer}".Trim();
        return string.IsNullOrEmpty(combined)
            ? null
            : combined.Length <= DiscordConfig.MaxMessageSize
                ? combined
                : combined.Truncate(DiscordConfig.MaxMessageSize);
    }

    private static Embed[] ExtractRichEmbeds(IReadOnlyCollection<IEmbed> embeds)
    {
        if (embeds.Count == 0) return [];

        List<Embed> result = [];
        var totalLength = 0;

        foreach (var embed in embeds)
        {
            if (embed.Type != EmbedType.Rich) continue;
            if (result.Count >= 10) break;

            var built = embed.ToEmbedBuilder().Build();
            if (totalLength + built.Length > 6000) break;

            result.Add(built);
            totalLength += built.Length;
        }

        return [.. result];
    }

    private static string BuildWebhookUsername(
        IUser author,
        SocketGuildChannel sourceChannel,
        ulong targetGuildId,
        bool showOriginTag,
        int sourceGuildEndpointCount)
    {
        var baseName = (author as SocketGuildUser)?.DisplayName ?? author.GlobalName ?? author.Username;
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "User";

        string combined;
        if (showOriginTag)
        {
            var tag = sourceChannel.Guild.Id == targetGuildId
                ? $" (#{sourceChannel.Name})"
                : sourceGuildEndpointCount > 1
                    ? $" (#{sourceChannel.Name} | {sourceChannel.Guild.Name})"
                    : $" [{sourceChannel.Guild.Name}]";

            if (tag.Length > 40)
                tag = tag[..39] + (tag.EndsWith(']') ? "]" : ")");

            var maxBaseLen = Math.Max(1, 80 - tag.Length);
            combined = $"{baseName.Truncate(maxBaseLen, "")}{tag}";
        }
        else
        {
            combined = baseName;
        }

        // Discord rejects webhook usernames containing "discord" or "clyde"
        combined = ForbiddenWebhookNameRegex().Replace(combined, static m => $"{m.Value[0]}\u200B{m.Value[1..]}");
        combined = combined.Trim();

        if (combined.Length == 0) return "User";
        return combined.Truncate(80, "");
    }

    private void EnqueueTunnelWork(int tunnelId, Func<Task> work)
    {
        var channel = _tunnelQueues.GetOrAdd(tunnelId, id =>
        {
            var ch = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
            _ = Task.Run(() => ProcessTunnelQueueAsync(id, ch.Reader, _shutdownCts.Token), CancellationToken.None);
            return ch;
        });

        channel.Writer.TryWrite(work);
    }

    private async Task ProcessTunnelQueueAsync(int tunnelId, ChannelReader<Func<Task>> reader,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var work in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Unhandled error processing queued work for Tunnel #{TunnelId}.", tunnelId);
                }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunPeriodicCleanupAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
            try
            {
                await Task.Delay(CleanupInterval, cancellationToken).ConfigureAwait(false);
                await using var uow = await uowFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
                var deleted = await uow.Tunnels.DeleteOldMappingsAsync(DateTime.UtcNow - MappingRetention)
                    .ConfigureAwait(false);
                if (deleted > 0)
                    logger.LogInformation("Pruned {Count} expired tunnel message mapping(s).", deleted);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error pruning old tunnel message mappings.");
            }
    }

    [GeneratedRegex("(discord|clyde)", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenWebhookNameRegex();

    private sealed record ReplyContext(
        string AuthorName,
        string? Snippet,
        Dictionary<ulong, TunnelMessageMappingEntity> GroupByChannel);

    private sealed record DownloadedAttachment(
        IAttachment Source,
        string Filename,
        string? Description,
        bool IsSpoiler,
        byte[] Data,
        ulong Size);
}