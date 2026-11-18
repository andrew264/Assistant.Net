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
    private static readonly TimeSpan MappingRetention = TimeSpan.FromDays(30);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(12);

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
        configService.TunnelClosed += HandleTunnelClosed;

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
        configService.TunnelClosed -= HandleTunnelClosed;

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

    private Task HandleMessageReceivedAsync(SocketMessage message)
    {
        if (message.Channel is not SocketTextChannel sourceChannel) return Task.CompletedTask;
        if (message.Source is not (MessageSource.User or MessageSource.Bot)) return Task.CompletedTask;
        if (message.Author.IsWebhook) return Task.CompletedTask;

        if (!configService.TryGetTunnelForChannel(sourceChannel.Id, out var tunnel) || tunnel == null)
            return Task.CompletedTask;

        if (!tunnel.IsEnabled) return Task.CompletedTask;
        if (tunnel.Direction == TunnelDirection.OneWay && sourceChannel.Id != tunnel.ChannelAId)
            return Task.CompletedTask;
        if (message.Author.IsBot && !tunnel.SyncBotMessages)
            return Task.CompletedTask;

        var targetChannelId = sourceChannel.Id == tunnel.ChannelAId ? tunnel.ChannelBId : tunnel.ChannelAId;
        var targetGuildId = sourceChannel.Id == tunnel.ChannelAId ? tunnel.GuildBId : tunnel.GuildAId;

        EnqueueTunnelWork(tunnel.Id,
            () => ProcessIncomingMessageAsync(tunnel, message, targetChannelId, targetGuildId));
        return Task.CompletedTask;
    }

    private Task HandleMessageUpdatedAsync(Cacheable<IMessage, ulong> beforeCache, SocketMessage after,
        ISocketMessageChannel channel)
    {
        if (channel is not SocketTextChannel sourceChannel) return Task.CompletedTask;
        if (after.Author.IsWebhook) return Task.CompletedTask;

        if (!configService.TryGetTunnelForChannel(sourceChannel.Id, out var tunnel) || tunnel == null)
            return Task.CompletedTask;

        if (!tunnel.IsEnabled) return Task.CompletedTask;
        if (tunnel.Direction == TunnelDirection.OneWay && sourceChannel.Id != tunnel.ChannelAId)
            return Task.CompletedTask;
        if (after.Author.IsBot && !tunnel.SyncBotMessages)
            return Task.CompletedTask;

        EnqueueTunnelWork(tunnel.Id, () =>
        {
            if (beforeCache is { HasValue: true, Value: var before } &&
                before.Content == after.Content &&
                before.Embeds.Count(e => e.Type == EmbedType.Rich) == after.Embeds.Count(e => e.Type == EmbedType.Rich))
                return Task.CompletedTask;

            return ProcessUpdatedMessageAsync(tunnel, after, sourceChannel.Id);
        });

        return Task.CompletedTask;
    }

    private Task HandleMessageDeletedAsync(Cacheable<IMessage, ulong> messageCache,
        Cacheable<IMessageChannel, ulong> channelCache)
    {
        var channelId = channelCache.Id;
        if (!configService.TryGetTunnelForChannel(channelId, out var tunnel) || tunnel == null)
            return Task.CompletedTask;

        if (tunnel.Direction == TunnelDirection.OneWay && channelId != tunnel.ChannelAId)
            return Task.CompletedTask;

        EnqueueTunnelWork(tunnel.Id, () => ProcessDeletedMessageAsync(tunnel, messageCache.Id));
        return Task.CompletedTask;
    }

    private Task HandleMessagesBulkDeletedAsync(IReadOnlyCollection<Cacheable<IMessage, ulong>> messageCaches,
        Cacheable<IMessageChannel, ulong> channelCache)
    {
        var channelId = channelCache.Id;
        if (!configService.TryGetTunnelForChannel(channelId, out var tunnel) || tunnel == null)
            return Task.CompletedTask;

        if (tunnel.Direction == TunnelDirection.OneWay && channelId != tunnel.ChannelAId)
            return Task.CompletedTask;

        var messageIds = messageCaches.Select(m => m.Id).ToList();
        EnqueueTunnelWork(tunnel.Id, () => ProcessBulkDeletedMessagesAsync(tunnel, messageIds));
        return Task.CompletedTask;
    }

    private Task HandleChannelDestroyedAsync(SocketChannel channel)
    {
        if (!configService.TryGetTunnelForChannel(channel.Id, out var tunnel) || tunnel == null)
            return Task.CompletedTask;

        EnqueueTunnelWork(tunnel.Id, () => configService.RemoveByChannelIdAsync(channel.Id));
        return Task.CompletedTask;
    }

    private async Task ProcessIncomingMessageAsync(
        TunnelEntity tunnel,
        SocketMessage message,
        ulong targetChannelId,
        ulong targetGuildId)
    {
        if (client.GetChannel(targetChannelId) is not SocketTextChannel targetChannel)
        {
            logger.LogWarning("Tunnel #{TunnelId}: Target channel {ChannelId} not found.", tunnel.Id, targetChannelId);
            return;
        }

        var webhookClient = await webhookService.GetOrCreateWebhookClientAsync(targetChannelId).ConfigureAwait(false);
        if (webhookClient == null) return;

        var username = SanitizeWebhookUsername(message.Author);
        var avatarUrl = (message.Author as IGuildUser)?.GetGuildAvatarUrl(size: 512)
                        ?? message.Author.GetDisplayAvatarUrl(size: 512)
                        ?? message.Author.GetDefaultAvatarUrl();

        var replyHeader = await BuildReplyHeaderAsync(tunnel.Id, message, targetChannelId, targetGuildId)
            .ConfigureAwait(false);

        var maxUploadLimit = Math.Max(targetChannel.Guild.MaxUploadLimit, FreeTierMaxUploadBytes);
        var (uploadableAttachments, oversizedAttachments) =
            SplitAttachmentsByLimit(message.Attachments, maxUploadLimit);

        var embeds = ExtractRichEmbeds(message.Embeds);
        var content = BuildFinalContent(replyHeader, message.Content, oversizedAttachments, message.Stickers);

        if (string.IsNullOrWhiteSpace(content) && uploadableAttachments.Count == 0 && embeds.Length == 0)
            return;

        List<FileAttachment> files = [];
        try
        {
            if (uploadableAttachments.Count > 0)
                files = await AttachmentUtils
                    .DownloadAttachmentsAsync(uploadableAttachments, httpClientFactory, logger)
                    .ConfigureAwait(false);

            ulong relayedMsgId;
            if (files.Count > 0)
            {
                try
                {
                    relayedMsgId = await webhookClient.SendFilesAsync(
                        files,
                        content,
                        embeds: embeds,
                        username: username,
                        avatarUrl: avatarUrl,
                        allowedMentions: AllowedMentions.None
                    ).ConfigureAwait(false);
                }
                catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.RequestEntityTooLarge)
                {
                    logger.LogWarning(ex,
                        "Tunnel #{TunnelId}: Payload exceeded upload limit for Guild {GuildId}. Falling back to attachment URLs.",
                        tunnel.Id, targetGuildId);

                    var fallbackContent =
                        BuildFinalContent(replyHeader, message.Content, message.Attachments, message.Stickers);
                    if (string.IsNullOrWhiteSpace(fallbackContent) && embeds.Length == 0) return;

                    relayedMsgId = await webhookClient.SendMessageAsync(
                        fallbackContent,
                        embeds: embeds,
                        username: username,
                        avatarUrl: avatarUrl,
                        allowedMentions: AllowedMentions.None
                    ).ConfigureAwait(false);
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(content) && embeds.Length == 0 && message.Attachments.Count > 0)
                    content = BuildFinalContent(replyHeader, message.Content, message.Attachments, message.Stickers);

                if (string.IsNullOrWhiteSpace(content) && embeds.Length == 0) return;

                relayedMsgId = await webhookClient.SendMessageAsync(
                    content,
                    embeds: embeds,
                    username: username,
                    avatarUrl: avatarUrl,
                    allowedMentions: AllowedMentions.None
                ).ConfigureAwait(false);
            }

            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
            uow.Tunnels.AddMapping(new TunnelMessageMappingEntity
            {
                TunnelId = tunnel.Id,
                SourceChannelId = message.Channel.Id,
                SourceMessageId = message.Id,
                TargetChannelId = targetChannelId,
                TargetMessageId = relayedMsgId,
                CreatedAt = DateTime.UtcNow
            });
            await uow.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Tunnel #{TunnelId}: Failed to relay message {MessageId} to Channel {ChannelId}.",
                tunnel.Id, message.Id, targetChannelId);
        }
        finally
        {
            AttachmentUtils.DisposeFileAttachments(files);
        }
    }

    private async Task ProcessUpdatedMessageAsync(TunnelEntity tunnel, SocketMessage after, ulong sourceChannelId)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var mapping = await uow.Tunnels.GetMappingBySourceAsync(tunnel.Id, after.Id).ConfigureAwait(false);
        if (mapping == null) return;

        var webhookClient = await webhookService.GetOrCreateWebhookClientAsync(mapping.TargetChannelId)
            .ConfigureAwait(false);
        if (webhookClient == null) return;

        var targetGuildId = sourceChannelId == tunnel.ChannelAId ? tunnel.GuildBId : tunnel.GuildAId;
        var replyHeader = await BuildReplyHeaderAsync(tunnel.Id, after, mapping.TargetChannelId, targetGuildId)
            .ConfigureAwait(false);

        var targetChannel = client.GetChannel(mapping.TargetChannelId) as SocketTextChannel;
        var maxUploadLimit = Math.Max(targetChannel?.Guild.MaxUploadLimit ?? FreeTierMaxUploadBytes,
            FreeTierMaxUploadBytes);
        var (_, oversizedAttachments) = SplitAttachmentsByLimit(after.Attachments, maxUploadLimit);

        var embeds = ExtractRichEmbeds(after.Embeds);
        var content = BuildFinalContent(replyHeader, after.Content, oversizedAttachments, after.Stickers);

        if (string.IsNullOrWhiteSpace(content) && embeds.Length == 0 && after.Attachments.Count == 0)
            return;

        try
        {
            await webhookClient.ModifyMessageAsync(mapping.TargetMessageId, props =>
            {
                props.Content = content ?? string.Empty;
                props.Embeds = embeds;
                props.AllowedMentions = AllowedMentions.None;
            }).ConfigureAwait(false);
        }
        catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
        {
            uow.Tunnels.RemoveMapping(mapping);
            await uow.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Tunnel #{TunnelId}: Failed to modify relayed message {TargetMessageId}.",
                tunnel.Id, mapping.TargetMessageId);
        }
    }

    private async Task ProcessDeletedMessageAsync(TunnelEntity tunnel, ulong sourceMessageId)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var mapping = await uow.Tunnels.GetMappingBySourceAsync(tunnel.Id, sourceMessageId).ConfigureAwait(false);
        if (mapping == null) return;

        var webhookClient = await webhookService.GetOrCreateWebhookClientAsync(mapping.TargetChannelId)
            .ConfigureAwait(false);

        if (webhookClient != null)
            try
            {
                await webhookClient.DeleteMessageAsync(mapping.TargetMessageId).ConfigureAwait(false);
            }
            catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
            {
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Tunnel #{TunnelId}: Failed to delete relayed message {TargetMessageId}.",
                    tunnel.Id, mapping.TargetMessageId);
            }

        uow.Tunnels.RemoveMapping(mapping);
        await uow.SaveChangesAsync().ConfigureAwait(false);
    }

    private async Task ProcessBulkDeletedMessagesAsync(TunnelEntity tunnel, List<ulong> sourceMessageIds)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        var mappings = await uow.Tunnels.GetMappingsBySourceIdsAsync(tunnel.Id, sourceMessageIds)
            .ConfigureAwait(false);
        if (mappings.Count == 0) return;

        foreach (var mapping in mappings)
        {
            var webhookClient = await webhookService.GetOrCreateWebhookClientAsync(mapping.TargetChannelId)
                .ConfigureAwait(false);
            if (webhookClient == null) continue;

            try
            {
                await webhookClient.DeleteMessageAsync(mapping.TargetMessageId).ConfigureAwait(false);
            }
            catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
            {
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Tunnel #{TunnelId}: Failed to delete relayed message {TargetMessageId} during bulk delete.",
                    tunnel.Id, mapping.TargetMessageId);
            }
        }

        uow.Tunnels.RemoveMappings(mappings);
        await uow.SaveChangesAsync().ConfigureAwait(false);
    }

    private async Task<string?> BuildReplyHeaderAsync(
        int tunnelId,
        SocketMessage message,
        ulong targetChannelId,
        ulong targetGuildId)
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
        var mapping = await uow.Tunnels.GetMappingForReplyAsync(tunnelId, refMessageId).ConfigureAwait(false);

        if (mapping != null)
        {
            var targetRefId = mapping.SourceChannelId == targetChannelId
                ? mapping.SourceMessageId
                : mapping.TargetMessageId;

            var jumpUrl = $"https://discord.com/channels/{targetGuildId}/{targetChannelId}/{targetRefId}";
            return snippet != null
                ? $"> ↩️ [Replying to **{refAuthorName}**]({jumpUrl}): {snippet}"
                : $"> ↩️ [Replying to **{refAuthorName}**]({jumpUrl})";
        }

        if (referencedMessage == null) return null;

        return snippet != null
            ? $"> ↩️ Replying to **{refAuthorName}**: {snippet}"
            : $"> ↩️ Replying to **{refAuthorName}**";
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
            footerSb.AppendLine($"📎 [{att.Filename}](<{att.Url}>) ({att.Size.ToHumanSize()})");

        foreach (var sticker in stickers)
            footerSb.AppendLine(sticker.Format != StickerFormatType.Lottie
                ? CDN.GetStickerUrl(sticker.Id, sticker.Format)
                : $"🏷️ Sticker: **{sticker.Name}**");

        var footerText = footerSb.ToString().TrimEnd();
        var hasBody = !string.IsNullOrWhiteSpace(rawContent);
        var footer = footerText.Length > 0
            ? header.Length > 0 || hasBody ? $"\n{footerText}" : footerText
            : "";

        var maxBodyLength = Math.Max(0, DiscordConfig.MaxMessageSize - header.Length - footer.Length);
        var body = !hasBody || maxBodyLength == 0
            ? ""
            : maxBodyLength <= 3
                ? rawContent![..Math.Min(rawContent.Length, maxBodyLength)]
                : rawContent!.Truncate(maxBodyLength);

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

    private static string SanitizeWebhookUsername(IUser author)
    {
        var name = (author as SocketGuildUser)?.DisplayName ?? author.GlobalName ?? author.Username;
        if (string.IsNullOrWhiteSpace(name)) return "User";

        // Discord rejects webhook usernames containing "discord" or "clyde"
        name = ForbiddenWebhookNameRegex().Replace(name, static m => $"{m.Value[0]}\u200B{m.Value[1..]}");
        name = name.Trim();

        if (name.Length == 0) return "User";
        return name.Truncate(80, "");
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
}
