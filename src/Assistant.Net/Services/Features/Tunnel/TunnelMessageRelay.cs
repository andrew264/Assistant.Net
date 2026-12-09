using System.Collections.Concurrent;
using System.Net;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Services.Core;
using Assistant.Net.Utilities;
using Discord;
using Discord.Net;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features.Tunnel;

internal sealed class TunnelMessageRelay(
    DiscordSocketClient client,
    TunnelConfigService configService,
    WebhookService webhookService,
    IHttpClientFactory httpClientFactory,
    IUnitOfWorkFactory uowFactory,
    ILogger<TunnelService> logger)
{
    private const ulong FreeTierMaxUploadBytes = 20UL * 1024 * 1024;
    private const int ConsecutiveFailureThreshold = 3;
    private readonly TunnelAttachments _attachments = new(httpClientFactory, logger);
    private readonly ConcurrentDictionary<(int TunnelId, ulong ChannelId), int> _endpointFailureCounts = new();

    internal async Task ProcessIncomingMessageAsync(
        TunnelEntity tunnel,
        SocketGuildChannel sourceChannel,
        SocketMessage message,
        List<TunnelEndpoint> targets)
    {
        var avatarUrl = (message.Author as IGuildUser)?.GetGuildAvatarUrl(size: 512)
                        ?? message.Author.GetDisplayAvatarUrl(size: 512)
                        ?? message.Author.GetDefaultAvatarUrl();

        var replyContext = await ResolveReplyContextAsync(tunnel.Id, message).ConfigureAwait(false);
        var embeds = TunnelMessageFormatter.ExtractRichEmbeds(message.Embeds);

        var maxLimitAcrossTargets = targets
            .Select(t => Math.Max(client.GetGuild(t.GuildId)?.MaxUploadLimit ?? FreeTierMaxUploadBytes,
                FreeTierMaxUploadBytes))
            .DefaultIfEmpty(FreeTierMaxUploadBytes)
            .Max();

        var (downloadedAttachments, failedAttachments) =
            await _attachments.DownloadCandidateAttachmentsAsync(message.Attachments, maxLimitAcrossTargets)
                .ConfigureAwait(false);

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
        TunnelReplyContext? replyContext,
        Embed[] embeds,
        List<TunnelAttachments.DownloadedAttachment> downloadedAttachments,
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

        using var webhookLease =
            await webhookService.GetOrCreateWebhookClientAsync(webhookChannelId).ConfigureAwait(false);
        if (webhookLease == null)
        {
            await RecordEndpointFailureAsync(tunnel.Id, target,
                "Could not access or create webhook (check Manage Webhooks permission).").ConfigureAwait(false);
            return (target, null);
        }

        var username = TunnelMessageFormatter.BuildWebhookUsername(message.Author, sourceChannel, target.GuildId,
            showOriginTag,
            sourceGuildEndpointCount);
        var replyHeader = TunnelMessageFormatter.FormatReplyHeader(replyContext, target.ChannelId);

        var maxUploadLimit = Math.Max(targetChannel.Guild.MaxUploadLimit, FreeTierMaxUploadBytes);
        var (uploadable, oversized) =
            TunnelAttachments.SplitDownloadedByLimit(downloadedAttachments, failedAttachments, maxUploadLimit);

        var content =
            TunnelMessageFormatter.BuildFinalContent(replyHeader, message.Content, oversized, message.Stickers);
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
                        TunnelMessageFormatter.BuildFinalContent(replyHeader, message.Content, message.Attachments,
                            message.Stickers);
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
                    content = TunnelMessageFormatter.BuildFinalContent(replyHeader, message.Content,
                        message.Attachments, message.Stickers);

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

    internal async Task ProcessUpdatedMessageAsync(TunnelEntity tunnel, SocketMessage after)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var relayedMappings = await uow.Tunnels.GetRelayedByOriginAsync(tunnel.Id, after.Id).ConfigureAwait(false);
        if (relayedMappings.Count == 0) return;

        var replyContext = await ResolveReplyContextAsync(tunnel.Id, after).ConfigureAwait(false);
        var embeds = TunnelMessageFormatter.ExtractRichEmbeds(after.Embeds);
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

            var replyHeader = TunnelMessageFormatter.FormatReplyHeader(replyContext, mapping.ChannelId);
            var maxUploadLimit = Math.Max(
                client.GetGuild(mapping.GuildId)?.MaxUploadLimit ?? FreeTierMaxUploadBytes,
                FreeTierMaxUploadBytes);
            var (_, oversized) = TunnelAttachments.SplitAttachmentsByLimit(after.Attachments, maxUploadLimit);

            var content =
                TunnelMessageFormatter.BuildFinalContent(replyHeader, after.Content, oversized, after.Stickers);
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

    internal async Task ProcessDeletedMessageAsync(TunnelEntity tunnel, ulong sourceMessageId)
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

    internal async Task ProcessBulkDeletedMessagesAsync(TunnelEntity tunnel, List<ulong> sourceMessageIds)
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

    private async Task<TunnelReplyContext?> ResolveReplyContextAsync(int tunnelId, SocketMessage message)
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

        return new TunnelReplyContext(refAuthorName, snippet, byChannel);
    }
}