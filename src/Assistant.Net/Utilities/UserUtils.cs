using System.Text;
using Assistant.Net.Services.Data;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Utilities;

public static class UserUtils
{
    internal static async Task SendAvatarAsync(IUser targetUser, IHttpClientFactory httpClientFactory, ILogger logger,
        Func<FileAttachment, MessageComponent, Task> sendAsync, Func<string, Task> reportErrorAsync,
        Func<Exception, Task> reportUnexpectedErrorAsync)
    {
        FileAttachment? fileAttachment = null;
        try
        {
            var (components, attachment, errorMessage) =
                await GenerateAvatarComponentsAsync(targetUser, httpClientFactory, logger).ConfigureAwait(false);
            fileAttachment = attachment;

            if (errorMessage is not null || components is null || !fileAttachment.HasValue)
            {
                await reportErrorAsync(errorMessage ?? "An unknown error occurred while fetching the avatar.")
                    .ConfigureAwait(false);
                return;
            }

            await sendAsync(fileAttachment.Value, components).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await reportUnexpectedErrorAsync(ex).ConfigureAwait(false);
        }
        finally
        {
            fileAttachment?.Dispose();
        }
    }

    public static async Task<(MessageComponent? Components, FileAttachment? Attachment, string? ErrorMessage)>
        GenerateAvatarComponentsAsync(IUser targetUser, IHttpClientFactory httpClientFactory, ILogger logger)
    {
        var avatarUrl = targetUser.EffectiveAvatarUrl;

        if (string.IsNullOrEmpty(avatarUrl))
            return (null, null, "Could not retrieve avatar URL for this user.");

        var displayUserName = targetUser.BestDisplayName;

        var fileName = Path.GetFileName(new Uri(avatarUrl).AbsolutePath);
        var fileAttachment = await AttachmentUtils
            .DownloadFileAsAttachmentAsync(avatarUrl, fileName, httpClientFactory, logger).ConfigureAwait(false);

        if (fileAttachment == null)
            return (null, null, $"Could not download avatar for {displayUserName}.");

        var userColor = (targetUser as IGuildUser)?.TopRoleColor;

        var components = new ComponentBuilderV2(
            new ContainerBuilder()
                .WithAccentColor(userColor)
                .WithTextDisplay(new TextDisplayBuilder($"## {displayUserName}'s Avatar"))
                .WithMediaGallery([$"attachment://{fileName}"])
                .WithActionRow(
                    new ActionRowBuilder()
                        .WithButton("Open Original", style: ButtonStyle.Link, url: avatarUrl)
                )
        ).Build();

        return (components, fileAttachment, null);
    }

    public static async Task<(MessageComponent Components, List<FileAttachment> Attachments)>
        BuildUserProfileUpdateComponentAsync(
            SocketUser before,
            SocketUser after,
            IHttpClientFactory httpClientFactory,
            ILogger logger)
    {
        var attachments = new List<FileAttachment>();
        var container = new ContainerBuilder();

        container.WithTextDisplay(new TextDisplayBuilder($"{after.Mention}'s Profile Updated"));

        container.WithSeparator();

        if (before.Username != after.Username)
            container.WithTextDisplay(
                new TextDisplayBuilder($"**Username:** `{before.Username}` → `{after.Username}`"));

        var beforeAvatarUrl = before.GetDisplayAvatarUrl(size: 1024);
        var afterAvatarUrl = after.GetDisplayAvatarUrl(size: 1024);

        if (beforeAvatarUrl != afterAvatarUrl)
        {
            container.WithTextDisplay(new TextDisplayBuilder("**New Avatar**"));
            var fileName = Path.GetFileName(new Uri(afterAvatarUrl).AbsolutePath);
            var afterAttachment = await AttachmentUtils
                .DownloadFileAsAttachmentAsync(afterAvatarUrl, fileName, httpClientFactory, logger)
                .ConfigureAwait(false);

            if (afterAttachment.HasValue)
            {
                attachments.Add(afterAttachment.Value);
                container.WithMediaGallery([$"attachment://{fileName}"]);
            }
            else
            {
                afterAttachment?.Dispose();
                logger.LogWarning("Failed to download avatar for user update {UserId}. Falling back to URLs.",
                    after.Id);
                container.WithMediaGallery([afterAvatarUrl]);
            }
        }

        container
            .WithSeparator()
            .WithTextDisplay(
                new TextDisplayBuilder(
                    $"User ID: {after.Id} | {TimestampTag.FromDateTimeOffset(DateTimeOffset.UtcNow)}"));

        return (new ComponentBuilderV2(container).Build(), attachments);
    }

    internal static Task<MessageComponent> GenerateUserInfoForRequesterAsync(IUser requester, IUser? user,
        UserService userService, DiscordSocketClient client)
    {
        var showSensitiveInfo = requester is SocketGuildUser guildUser && guildUser.GuildPermissions.Administrator;
        return GenerateUserInfoV2Async(user ?? requester, showSensitiveInfo, userService, client);
    }

    public static async Task<MessageComponent> GenerateUserInfoV2Async(IUser targetUser, bool showSensitiveInfo,
        UserService userService, DiscordSocketClient client)
    {
        SocketGuildUser? guildUser = null;
        if (targetUser is SocketGuildUser sgu)
        {
            guildUser = sgu;
        }
        else
        {
            var mutualGuild = client.Guilds.FirstOrDefault(g => g.GetUser(targetUser.Id) != null);
            if (mutualGuild != null)
                guildUser = mutualGuild.GetUser(targetUser.Id);
        }

        var userModel = await userService.GetUserAsync(targetUser.Id).ConfigureAwait(false);

        var displayName = guildUser?.DisplayName ?? targetUser.GlobalName ?? targetUser.Username;
        var avatarUrl = targetUser.GetDisplayAvatarUrl(size: 2048) ?? targetUser.GetDefaultAvatarUrl();
        var accentColor = guildUser?.TopRoleColor;

        var timestampsContent = new StringBuilder();
        timestampsContent.AppendLine($"**Account Created:** {targetUser.CreatedAt.GetRelativeTime()}");
        if (guildUser?.JoinedAt is { } joinedAt)
            timestampsContent.AppendLine($"**Joined Server:** {joinedAt.GetRelativeTime()}");
        if (showSensitiveInfo && userModel?.LastSeen is { } lastSeen)
        {
            var statusFieldName = guildUser?.Status == UserStatus.Offline ? "Last Seen:" : "Online for:";
            timestampsContent.AppendLine($"**{statusFieldName}** {lastSeen.GetRelativeTime()}");
        }

        string? roleString = null;
        var roles = guildUser?.Roles.Where(r => !r.IsEveryone).OrderByDescending(r => r.Position).ToList();
        if (roles is { Count: > 0 })
            roleString = string.Join(" ", roles.Select(r => r.Mention)).Truncate(2500);

        var activities = (guildUser?.Activities ?? targetUser.Activities).ToList();

        var container = new ContainerBuilder()
            .WithAccentColor(accentColor);

        var headerSection = new SectionBuilder()
            .AddComponent(new TextDisplayBuilder($"# {displayName}"))
            .AddComponent(new TextDisplayBuilder($"@{targetUser.Username} | {targetUser.Mention}"));

        if (!string.IsNullOrWhiteSpace(userModel?.About))
            headerSection.AddComponent(new TextDisplayBuilder(userModel.About));

        headerSection.WithAccessory(new ThumbnailBuilder
        {
            Media = new UnfurledMediaItemProperties { Url = avatarUrl },
            Size = ThumbnailSize.Large
        });

        container.WithSection(headerSection);

        container.WithSeparator()
            .WithTextDisplay(new TextDisplayBuilder(timestampsContent.ToString()));

        var activityComponents = new List<IMessageComponentBuilder>();
        foreach (var activity in activities) AddActivityComponent(activityComponents, activity);

        var hasCollapsible = roleString != null || activityComponents.Count > 0;
        if (hasCollapsible)
            container.WithCollapsible(collapsible =>
            {
                if (roleString != null)
                    collapsible.AddItem(
                        $"Roles ({roles!.Count})",
                        [new TextDisplayBuilder(roleString)],
                        $"Top role: {roles[0].Name}".Truncate(100),
                        false);

                if (activityComponents.Count > 0)
                    collapsible.AddItem(
                        $"Activities ({activityComponents.Count})",
                        activityComponents,
                        isExpanded: true);
            });

        if (!string.IsNullOrEmpty(avatarUrl))
        {
            if (!hasCollapsible)
                container.WithSeparator();
            container.WithActionRow(new ActionRowBuilder()
                .WithButton("View Avatar", style: ButtonStyle.Link, url: avatarUrl));
        }

        return new ComponentBuilderV2(container).Build();
    }

    private static void AddActivityComponent(List<IMessageComponentBuilder> components, IActivity activity)
    {
        switch (activity)
        {
            case SpotifyGame spotify:
                var spotifyText =
                    $"**Listening to Spotify**\n{spotify.TrackTitle.AsMarkdownLink(spotify.TrackUrl)}\nby {string.Join(", ", spotify.Artists)}";
                if (!string.IsNullOrWhiteSpace(spotify.AlbumArtUrl))
                    components.Add(new SectionBuilder()
                        .AddComponent(new TextDisplayBuilder(spotifyText))
                        .WithAccessory(new ThumbnailBuilder
                        {
                            Media = new UnfurledMediaItemProperties { Url = spotify.AlbumArtUrl },
                            Size = ThumbnailSize.Small
                        }));
                else
                    components.Add(new TextDisplayBuilder(spotifyText));
                break;

            case RichGame richGame:
                var richGameText = new StringBuilder($"**Playing {richGame.Name}**");
                if (!string.IsNullOrWhiteSpace(richGame.Details)) richGameText.AppendLine($"\n{richGame.Details}");
                if (!string.IsNullOrWhiteSpace(richGame.State)) richGameText.AppendLine($"\n{richGame.State}");
                if (richGame.Timestamps?.Start is { } startTime)
                    richGameText.AppendLine($"\nElapsed: {startTime.GetRelativeTime()}");

                var largeAssetUrl = richGame.LargeAsset?.GetImageUrl();
                if (!string.IsNullOrWhiteSpace(largeAssetUrl))
                    components.Add(new SectionBuilder()
                        .AddComponent(new TextDisplayBuilder(richGameText.ToString()))
                        .WithAccessory(new ThumbnailBuilder
                        {
                            Media = new UnfurledMediaItemProperties { Url = largeAssetUrl },
                            Size = ThumbnailSize.Small
                        }));
                else
                    components.Add(new TextDisplayBuilder(richGameText.ToString()));
                break;

            case StreamingGame streamingGame:
                components.Add(new SectionBuilder()
                    .AddComponent(
                        new TextDisplayBuilder($"**Streaming on {streamingGame.Details}**\n{streamingGame.Name}"))
                    .WithAccessory(new ButtonBuilder("Watch Stream", style: ButtonStyle.Link, url: streamingGame.Url)));
                break;

            case CustomStatusGame custom:
                var customStatusContent = new StringBuilder();
                if (custom.Emote is Emote customEmote) customStatusContent.Append($"{customEmote} ");
                if (!string.IsNullOrWhiteSpace(custom.State)) customStatusContent.Append(custom.State);

                if (customStatusContent.Length > 0)
                    components.Add(new TextDisplayBuilder($"**Custom Status:** {customStatusContent}"));
                break;

            case Game game:
                components.Add(new TextDisplayBuilder($"{game.Type} {game.Name}"));
                break;
        }
    }
}