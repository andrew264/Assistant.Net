using System.Net;
using Discord;
using Discord.Net;
using Discord.Webhook;
using Discord.WebSocket;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Core;

public class WebhookService(
    DiscordSocketClient client,
    IHttpClientFactory httpClientFactory,
    IMemoryCache memoryCache,
    ILogger<WebhookService> logger)
{
    public const string DefaultWebhookName = "Assistant";
    private const string WebhookCachePrefix = "webhook_client:";
    private static readonly TimeSpan WebhookCacheDuration = TimeSpan.FromHours(2);
    private readonly Dictionary<ulong, ChannelLock> _channelLocks = new();

    private readonly Lock _channelLocksGate = new();

    public async Task<DiscordWebhookClient?> GetOrCreateWebhookClientAsync(
        ulong channelId,
        string webhookName = DefaultWebhookName,
        string? defaultAvatarUrl = null)
    {
        var resolvedChannelId = client.GetChannel(channelId) is SocketThreadChannel thread
            ? thread.ParentChannel.Id
            : channelId;

        var cacheKey = $"{WebhookCachePrefix}{resolvedChannelId}:{webhookName}";

        if (memoryCache.TryGetValue(cacheKey, out DiscordWebhookClient? cachedClient) && cachedClient != null)
        {
            logger.LogTrace("Webhook client cache hit for Channel {ChannelId}, Name {WebhookName}",
                resolvedChannelId, webhookName);
            return cachedClient;
        }

        ChannelLock channelLock;
        lock (_channelLocksGate)
        {
            if (!_channelLocks.TryGetValue(resolvedChannelId, out var entry))
            {
                entry = new ChannelLock();
                _channelLocks.Add(resolvedChannelId, entry);
            }

            // Register before waiting so the entry stays alive for queued callers.
            entry.Users++;
            channelLock = entry;
        }

        try
        {
            await channelLock.Semaphore.WaitAsync().ConfigureAwait(false);
            try
            {
                if (memoryCache.TryGetValue(cacheKey, out cachedClient) && cachedClient != null)
                    return cachedClient;

                return await ResolveAndCacheWebhookAsync(resolvedChannelId, webhookName, defaultAvatarUrl, cacheKey)
                    .ConfigureAwait(false);
            }
            finally
            {
                channelLock.Semaphore.Release();
            }
        }
        finally
        {
            lock (_channelLocksGate)
            {
                if (--channelLock.Users == 0)
                {
                    _channelLocks.Remove(resolvedChannelId);
                    channelLock.Semaphore.Dispose();
                }
            }
        }
    }

    public void InvalidateCache(ulong channelId, string webhookName = DefaultWebhookName)
    {
        var resolvedChannelId = client.GetChannel(channelId) is SocketThreadChannel thread
            ? thread.ParentChannel.Id
            : channelId;
        memoryCache.Remove($"{WebhookCachePrefix}{resolvedChannelId}:{webhookName}");
    }

    private async Task<DiscordWebhookClient?> ResolveAndCacheWebhookAsync(
        ulong channelId,
        string webhookName,
        string? defaultAvatarUrl,
        string cacheKey)
    {
        var rawChannel = client.GetChannel(channelId);
        if (rawChannel is SocketThreadChannel thread)
            rawChannel = thread.ParentChannel;

        if (rawChannel is not (SocketGuildChannel guildChannel and IIntegrationChannel integrationChannel))
        {
            logger.LogWarning("Channel {ChannelId} not found or does not support webhooks.", channelId);
            return null;
        }

        if (!guildChannel.Guild.CurrentUser.GetPermissions(guildChannel).ManageWebhooks)
        {
            logger.LogError(
                "Bot lacks 'Manage Webhooks' in channel {ChannelId} ({ChannelName}), Guild {GuildId}.",
                channelId, guildChannel.Name, guildChannel.Guild.Id);
            return null;
        }

        var existing = await FindExistingWebhookAsync(guildChannel, integrationChannel, webhookName)
            .ConfigureAwait(false);
        var webhook = existing ?? await CreateWebhookAsync(guildChannel, integrationChannel, webhookName,
            defaultAvatarUrl).ConfigureAwait(false);

        if (webhook is null)
            return null;

        var webhookClient = new DiscordWebhookClient(webhook);
        memoryCache.Set(cacheKey, webhookClient, WebhookCacheDuration);
        return webhookClient;
    }

    private async Task<IWebhook?> FindExistingWebhookAsync(
        SocketGuildChannel guildChannel,
        IIntegrationChannel integrationChannel,
        string webhookName)
    {
        try
        {
            var webhooks = await integrationChannel.GetWebhooksAsync().ConfigureAwait(false);
            var match = webhooks.FirstOrDefault(w => w.Name == webhookName && w.Creator?.Id == client.CurrentUser.Id)
                        ?? webhooks.FirstOrDefault(w => w.Name == webhookName);

            if (match is not null)
                logger.LogDebug("Found existing webhook '{Name}' ({Id}) in channel {ChannelId}.", match.Name, match.Id,
                    guildChannel.Id);

            return match;
        }
        catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.Forbidden)
        {
            logger.LogError(ex, "Forbidden to list webhooks in channel {ChannelId} ({Name}).", guildChannel.Id,
                guildChannel.Name);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to list webhooks in channel {ChannelId} ({Name}).", guildChannel.Id,
                guildChannel.Name);
            return null;
        }
    }

    private async Task<IWebhook?> CreateWebhookAsync(
        SocketGuildChannel guildChannel,
        IIntegrationChannel integrationChannel,
        string webhookName,
        string? defaultAvatarUrl)
    {
        logger.LogInformation("Creating webhook '{Name}' in channel {ChannelId}.", webhookName, guildChannel.Id);

        await using var avatarStream = await TryFetchAvatarAsync(defaultAvatarUrl).ConfigureAwait(false);

        try
        {
            var webhook = await integrationChannel.CreateWebhookAsync(webhookName, avatarStream).ConfigureAwait(false);
            logger.LogInformation("Created webhook '{Name}' ({Id}) in channel {ChannelId}.", webhook.Name, webhook.Id,
                guildChannel.Id);
            return webhook;
        }
        catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.Forbidden)
        {
            logger.LogError(ex, "Forbidden to create webhook '{Name}' in channel {ChannelId} ({ChannelName}).",
                webhookName, guildChannel.Id, guildChannel.Name);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create webhook '{Name}' in channel {ChannelId} ({ChannelName}).",
                webhookName, guildChannel.Id, guildChannel.Name);
            return null;
        }
    }

    private async Task<Stream?> TryFetchAvatarAsync(string? defaultAvatarUrl)
    {
        var url = defaultAvatarUrl
                  ?? client.CurrentUser.GetDisplayAvatarUrl()
                  ?? client.CurrentUser.GetDefaultAvatarUrl();

        if (string.IsNullOrEmpty(url))
            return null;

        try
        {
            using var httpClient = httpClientFactory.CreateClient("WebhookAvatar");
            var response = await httpClient.GetAsync(url).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Failed to download avatar (HTTP {Status}) from {Url}.", response.StatusCode, url);
                return null;
            }

            return await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Error downloading avatar for webhook. Proceeding without.");
            return null;
        }
    }

    private sealed class ChannelLock
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Users { get; set; }
    }
}