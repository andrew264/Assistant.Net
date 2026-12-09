using System.Net;
using Assistant.Net.Utilities;
using Discord;
using Discord.Net;
using Discord.Rest;
using Discord.Webhook;
using Discord.WebSocket;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Assistant.Net.Services.Core;

public class WebhookService(
    DiscordSocketClient client,
    IHttpClientFactory httpClientFactory,
    IMemoryCache memoryCache,
    IHostApplicationLifetime applicationLifetime,
    ILogger<WebhookService> logger)
{
    public const string DefaultWebhookName = "Assistant";
    private const string WebhookCachePrefix = "webhook_client:";
    private static readonly TimeSpan WebhookCacheDuration = TimeSpan.FromHours(2);
    private readonly AsyncKeyedLock<ulong> _channelLocks = new();

    public async Task<WebhookClientLease?> GetOrCreateWebhookClientAsync(
        ulong channelId,
        string webhookName = DefaultWebhookName,
        string? defaultAvatarUrl = null)
    {
        var resolvedChannelId = client.GetChannel(channelId) is SocketThreadChannel thread
            ? thread.ParentChannel.Id
            : channelId;

        var cacheKey = $"{WebhookCachePrefix}{resolvedChannelId}:{webhookName}";

        var cachedClient = RentCachedClient(cacheKey);
        if (cachedClient is not null)
        {
            logger.LogTrace("Webhook client cache hit for Channel {ChannelId}, Name {WebhookName}",
                resolvedChannelId, webhookName);
            return cachedClient;
        }

        using var channelLock = await _channelLocks.AcquireAsync(resolvedChannelId).ConfigureAwait(false);
        return RentCachedClient(cacheKey) ??
               await ResolveAndCacheWebhookAsync(resolvedChannelId, webhookName, defaultAvatarUrl, cacheKey)
                   .ConfigureAwait(false);
    }

    private WebhookClientLease? RentCachedClient(string cacheKey) =>
        memoryCache.TryGetValue(cacheKey, out CachedWebhook? cached) ? cached?.TryRent() : null;

    public void InvalidateCache(ulong channelId, string webhookName = DefaultWebhookName)
    {
        var resolvedChannelId = client.GetChannel(channelId) is SocketThreadChannel thread
            ? thread.ParentChannel.Id
            : channelId;
        memoryCache.Remove($"{WebhookCachePrefix}{resolvedChannelId}:{webhookName}");
    }

    private async Task<WebhookClientLease?> ResolveAndCacheWebhookAsync(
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

        return webhook is null ? null : CacheWebhook(cacheKey, webhook);
    }

    private WebhookClientLease CacheWebhook(string cacheKey, IWebhook webhook)
    {
        var entry = new CachedWebhook(webhook);
        // Acquire before publishing because eviction can run as soon as the entry is added.
        var lease = entry.TryRent()!;
        try
        {
            var options = new MemoryCacheEntryOptions()
                .SetAbsoluteExpiration(WebhookCacheDuration)
                .AddExpirationToken(new CancellationChangeToken(applicationLifetime.ApplicationStopping))
                .RegisterPostEvictionCallback(static (_, value, _, _) => ((CachedWebhook)value!).Retire());
            memoryCache.Set(cacheKey, entry, options);
            return lease;
        }
        catch
        {
            entry.Retire();
            lease.Dispose();
            throw;
        }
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

    public sealed class WebhookClientLease : IDisposable
    {
        private CachedWebhook? _entry;

        internal WebhookClientLease(CachedWebhook entry) => _entry = entry;

        public DiscordWebhookClient Client => Entry.Client;

        private CachedWebhook Entry => _entry ?? throw new ObjectDisposedException(nameof(WebhookClientLease));

        public Task DeleteMessageAfterDelayAsync(ulong messageId, int delayMs, ILogger logger) =>
            DeleteMessageAfterDelayAsync(Entry.Webhook, messageId, delayMs, logger);

        private static async Task DeleteMessageAfterDelayAsync(IWebhook webhook, ulong messageId, int delayMs,
            ILogger logger)
        {
            try
            {
                // Use the original webhook even if the cache entry expires during the delay.
                await Task.Delay(delayMs).ConfigureAwait(false);
                using var deletionClient = new DiscordWebhookClient(webhook, new DiscordRestConfig());
                await deletionClient.DeleteMessageAsync(messageId).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete webhook message {MessageId}.", messageId);
            }
        }

        public void Dispose() => Interlocked.Exchange(ref _entry, null)?.Return();
    }

    internal sealed class CachedWebhook(IWebhook webhook)
    {
        private readonly Lock _gate = new();
        private int _renters;
        private bool _retired;

        public IWebhook Webhook { get; } = webhook;
        public DiscordWebhookClient Client { get; } = new(webhook, new DiscordRestConfig());

        public WebhookClientLease? TryRent()
        {
            lock (_gate)
            {
                if (_retired) return null;

                _renters++;
                return new WebhookClientLease(this);
            }
        }

        public void Retire()
        {
            lock (_gate)
            {
                if (_retired) return;

                _retired = true;
                if (_renters == 0) Client.Dispose();
            }
        }

        public void Return()
        {
            lock (_gate)
            {
                if (--_renters == 0 && _retired) Client.Dispose();
            }
        }
    }
}
