using Assistant.Net.Services.Data;
using Assistant.Net.Utilities;
using Discord;
using Discord.Commands;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Info.Prefix;

public class InfoPrefixModule(
    DiscordSocketClient client,
    UserService userService,
    IHttpClientFactory httpClientFactory,
    ILogger<InfoPrefixModule> logger)
    : ModuleBase<SocketCommandContext>
{
    [Command("avatar")]
    [Alias("av", "pfp")]
    [Summary("Shows the avatar of a user or yourself.")]
    public async Task AvatarPrefixAsync([Summary("The user to get the avatar from.")] IUser? user = null)
    {
        var targetUser = user ?? Context.User;

        await UserUtils.SendAvatarAsync(targetUser, httpClientFactory, logger,
            (attachment, components) => Context.Channel.SendFileAsync(attachment, components: components,
                flags: MessageFlags.ComponentsV2, allowedMentions: AllowedMentions.None,
                messageReference: new MessageReference(Context.Message.Id)),
            error => ReplyAsync(error, allowedMentions: AllowedMentions.None),
            ReportUnexpectedErrorAsync).ConfigureAwait(false);

        Task ReportUnexpectedErrorAsync(Exception ex)
        {
            logger.LogError(ex, "Error sending avatar for {User} in prefix command", targetUser.Username);
            return ReplyAsync($"An error occurred while fetching the avatar for {targetUser.Username}.",
                allowedMentions: AllowedMentions.None);
        }
    }

    [Command("userinfo")]
    [Alias("user", "whois", "info")]
    [Summary("Get information about a user.")]
    public async Task UserInfoPrefixCommand([Summary("The user to get information about.")] IUser? user = null)
    {
        var components = await UserUtils.GenerateUserInfoForRequesterAsync(Context.User, user, userService, client)
            .ConfigureAwait(false);

        await ReplyAsync(components: components, allowedMentions: AllowedMentions.None,
                flags: MessageFlags.ComponentsV2)
            .ConfigureAwait(false);
    }
}