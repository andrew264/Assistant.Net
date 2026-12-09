using System.Net;
using Assistant.Net.Data.Entities;
using Assistant.Net.Services.Data;
using Discord;
using Discord.Net;
using Discord.Rest;
using Discord.Webhook;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features;

public class MessageCleanupWorker(
    MessageCleanupQueue queue,
    IDiscordClient client,
    ILogger<MessageCleanupWorker> logger) : BackgroundService
{
    private const int BatchSize = 50;
    private const int MaxAttempts = 6;
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(SweepInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                if (client.ConnectionState != ConnectionState.Connected) continue;

                try
                {
                    await SweepAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Failed to process pending message deletions.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task SweepAsync(CancellationToken stoppingToken)
    {
        var jobs = await queue.GetDueAsync(BatchSize, stoppingToken).ConfigureAwait(false);
        var webhookClients = new Dictionary<ulong, DiscordWebhookClient>();
        try
        {
            foreach (var job in jobs)
            {
                var claimId = await queue.TryClaimAsync(job, stoppingToken).ConfigureAwait(false);
                if (claimId is { } claim)
                    await ProcessJobAsync(job, claim, webhookClients, stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            foreach (var webhookClient in webhookClients.Values)
                webhookClient.Dispose();
        }
    }

    private async Task ProcessJobAsync(PendingMessageDeletion job, Guid claimId,
        Dictionary<ulong, DiscordWebhookClient> webhookClients, CancellationToken stoppingToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        request.CancelAfter(RequestTimeout);
        var options = new RequestOptions { CancelToken = request.Token };

        try
        {
            await DeleteMessageAsync(job, webhookClients, options).ConfigureAwait(false);
        }
        catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.NotFound)
        {
            // An earlier attempt or a moderator already removed the message or channel.
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            var attempt = job.FailedAttempts + 1;
            var status = (ex as HttpException)?.HttpCode;
            var errorCode = (ex as HttpException)?.DiscordCode;
            if (attempt < MaxAttempts)
            {
                var retryDelay = TimeSpan.FromMinutes(1 << job.FailedAttempts);
                logger.LogWarning(
                    "Message cleanup attempt {Attempt} for message {MessageId} in channel {ChannelId} failed ({Error}, HTTP {Status}, Discord {ErrorCode}). Retrying in {RetryDelay}.",
                    attempt, job.MessageId, job.ChannelId, ex.GetType().Name, status, errorCode, retryDelay);
                await queue.RetryAsync(job.MessageId, claimId, retryDelay, stoppingToken).ConfigureAwait(false);
                return;
            }

            logger.LogError(
                "Message cleanup failed after {Attempts} attempts for message {MessageId} in channel {ChannelId} ({Error}, HTTP {Status}, Discord {ErrorCode}).",
                attempt, job.MessageId, job.ChannelId, ex.GetType().Name, status, errorCode);
        }

        await queue.CompleteAsync(job.MessageId, claimId, stoppingToken).ConfigureAwait(false);
    }

    private async Task DeleteMessageAsync(PendingMessageDeletion job,
        Dictionary<ulong, DiscordWebhookClient> webhookClients, RequestOptions options)
    {
        if (job.WebhookId is { } webhookId)
            try
            {
                if (!webhookClients.TryGetValue(webhookId, out var webhookClient))
                {
                    var webhook = await client.GetWebhookAsync(webhookId, options)
                        .ConfigureAwait(false);
                    if (webhook?.ChannelId == job.ChannelId && !string.IsNullOrEmpty(webhook.Token))
                    {
                        webhookClient = new DiscordWebhookClient(webhook, new DiscordRestConfig());
                        webhookClients.Add(webhookId, webhookClient);
                    }
                }

                if (webhookClient is not null)
                {
                    await webhookClient.DeleteMessageAsync(job.MessageId, options).ConfigureAwait(false);
                    return;
                }
            }
            catch (HttpException ex) when (ex.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized ||
                                           (ex.HttpCode == HttpStatusCode.NotFound &&
                                            ex.DiscordCode != DiscordErrorCode.UnknownMessage))
            {
                // The bot can still delete the message directly if it has permission in the original channel.
            }

        if (await client.GetChannelAsync(job.ChannelId, options: options).ConfigureAwait(false) is IMessageChannel
            channel)
            await channel.DeleteMessageAsync(job.MessageId, options).ConfigureAwait(false);
    }
}