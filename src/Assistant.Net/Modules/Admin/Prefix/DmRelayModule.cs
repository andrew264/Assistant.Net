using System.Text;
using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Modules.Shared.Attributes;
using Assistant.Net.Services.Features;
using Assistant.Net.Utilities;
using Discord;
using Discord.Commands;
using Discord.Net;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Admin.Prefix;

public class DmRelayModule(
    DmRelayService dmRelayService,
    ILogger<DmRelayModule> logger,
    IHttpClientFactory httpClientFactory,
    IUnitOfWorkFactory uowFactory)
    : ModuleBase<SocketCommandContext>
{
    [Command("dm", RunMode = RunMode.Async)]
    [Summary("Sends a direct message to a user.")]
    [RequireBotOwnerCommand]
    public async Task DmCommandAsync(IUser user, [Remainder] string? msg = null)
    {
        if (string.IsNullOrWhiteSpace(msg) && Context.Message.Attachments.Count == 0)
        {
            await ReplyAsync("Please provide a message or attachment to send.", allowedMentions: AllowedMentions.None)
                .ConfigureAwait(false);
            return;
        }

        List<FileAttachment> files = [];

        try
        {
            files = await AttachmentUtils.DownloadAttachmentsAsync(Context.Message.Attachments, httpClientFactory,
                logger).ConfigureAwait(false);

            // Send the DM
            var dmChannel = await user.CreateDMChannelAsync().ConfigureAwait(false);
            var sentMessage = await dmChannel.SendFilesAsync(files, msg, embeds: Context.Message.Embeds.ToArray())
                .ConfigureAwait(false);

            await LogSentDmViaWebhookAsync(user, sentMessage).ConfigureAwait(false);

            try
            {
                await Context.Message.DeleteAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete owner dm command message {MessageId}", Context.Message.Id);
            }

            logger.LogInformation("[DM SENT by Owner Command] to {User} ({UserId}): {Content}", user, user.Id, msg);
        }
        catch (HttpException httpEx) when (httpEx.DiscordCode == DiscordErrorCode.CannotSendMessageToUser)
        {
            logger.LogError(httpEx, "Failed to send dm command to user {UserId} (User blocked bot or disabled DMs)",
                user.Id);
            await Context.Message.AddReactionAsync(Emoji.Parse("❌")).ConfigureAwait(false);
            await ReplyAsync($"Failed to send DM to {user.Mention}. User might have DMs disabled or blocked the bot.",
                allowedMentions: AllowedMentions.None).ConfigureAwait(false);
        }
        catch (HttpException httpEx) when (httpEx.DiscordCode ==
                                           DiscordErrorCode.CannotSendMessagesToThisUserDueToHavingNoMutualGuilds)
        {
            logger.LogError(httpEx, "Failed to send dm command to user {UserId} because there are no mutual guilds",
                user.Id);
            await Context.Message.AddReactionAsync(Emoji.Parse("❌")).ConfigureAwait(false);
            await ReplyAsync($"Failed to send DM to {user.Mention}. The bot shares no servers with this user.",
                allowedMentions: AllowedMentions.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send dm command to user {UserId}", user.Id);
            await Context.Message.AddReactionAsync(Emoji.Parse("❌")).ConfigureAwait(false);
        }
        finally
        {
            AttachmentUtils.DisposeFileAttachments(files);
        }
    }

    private async Task LogSentDmViaWebhookAsync(IUser recipientUser, IUserMessage sentDmMessage)
    {
        List<FileAttachment> logFiles = [];

        try
        {
            logFiles = await AttachmentUtils.DownloadAttachmentsAsync(sentDmMessage.Attachments, httpClientFactory,
                logger).ConfigureAwait(false);

            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(sentDmMessage.Content))
            {
                sb.AppendLine("- Content:");
                sb.AppendLine($"```{DmRelayService.SanitizeCodeBlock(sentDmMessage.Content)}```");
                var urlMatch = RegexPatterns.Url().Match(sentDmMessage.Content);
                if (urlMatch.Success) sb.AppendLine($"URL: {urlMatch.Groups["url"].Value}");
            }

            using var webhookLease = await dmRelayService.GetOrCreateUserRelayWebhookAsync(recipientUser)
                .ConfigureAwait(false);
            if (webhookLease == null)
            {
                logger.LogWarning("Could not get webhook to log dm command for user {UserId}", recipientUser.Id);
                return;
            }

            var relayMsgId = await webhookLease.Client.SendFilesAsync(logFiles, sb.ToString(),
                    username: Context.User.Username,
                    avatarUrl: Context.User.GetDisplayAvatarUrl() ?? Context.User.GetDefaultAvatarUrl())
                .ConfigureAwait(false);
            await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
            uow.DmRelay.AddMapping(new DmRelayMappingEntity
            {
                UserId = recipientUser.Id,
                OriginalMessageId = sentDmMessage.Id,
                RelayMessageId = relayMsgId
            });
            await uow.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to log owner dm command to relay channel for user {UserId}", recipientUser.Id);
        }
        finally
        {
            AttachmentUtils.DisposeFileAttachments(logFiles);
        }
    }
}