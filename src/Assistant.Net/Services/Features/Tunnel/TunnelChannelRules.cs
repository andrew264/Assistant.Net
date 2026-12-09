using Discord;
using Discord.WebSocket;

namespace Assistant.Net.Services.Features.Tunnel;

internal static class TunnelChannelRules
{
    internal static bool TryResolveChannelInfo(
        ISocketMessageChannel rawChannel,
        out SocketGuildChannel? guildChannel,
        out ulong? parentChannelId)
    {
        if (rawChannel is SocketThreadChannel thread)
        {
            if (thread.ParentChannel is SocketGuildChannel and IIntegrationChannel)
            {
                guildChannel = thread;
                parentChannelId = thread.ParentChannel.Id;
                return true;
            }

            guildChannel = null;
            parentChannelId = null;
            return false;
        }

        if (rawChannel is SocketTextChannel textChannel)
        {
            guildChannel = textChannel;
            parentChannelId = null;
            return true;
        }

        guildChannel = null;
        parentChannelId = null;
        return false;
    }

    internal static (bool IsValid, string? ErrorMessage) ValidateChannelPermissions(
        IGuildUser user,
        SocketGuildChannel channel)
    {
        if (channel is SocketThreadChannel thread)
        {
            if (thread.ParentChannel is not ({ } parentChannel and IIntegrationChannel))
                return (false, "This thread's parent channel does not support webhooks.");

            var userThreadPerms = user.GetPermissions(thread);
            var userParentPerms = user.GetPermissions(parentChannel);
            List<string> missingUserPerms = [];

            if (!userThreadPerms.ViewChannel) missingUserPerms.Add("View Channel");
            if (userThreadPerms is { ManageMessages: false, ManageThreads: false })
                missingUserPerms.Add("Manage Messages or Manage Threads");
            if (!userParentPerms.ManageWebhooks) missingUserPerms.Add("Manage Webhooks");

            if (missingUserPerms.Count > 0)
                return (false,
                    $"You lack the required permissions in {thread.Mention} (**{thread.Guild.Name}**): {string.Join(", ", missingUserPerms)}.");

            var botUser = thread.Guild.CurrentUser;
            if (botUser == null)
                return (false, $"Could not resolve bot permissions in **{thread.Guild.Name}**.");

            var botThreadPerms = botUser.GetPermissions(thread);
            var botParentPerms = botUser.GetPermissions(parentChannel);
            List<string> missingBotPerms = [];

            if (!botThreadPerms.ViewChannel) missingBotPerms.Add("View Channel");
            if (!botThreadPerms.SendMessagesInThreads) missingBotPerms.Add("Send Messages in Threads");
            if (!botParentPerms.ManageWebhooks) missingBotPerms.Add("Manage Webhooks");
            if (!botThreadPerms.EmbedLinks) missingBotPerms.Add("Embed Links");
            if (!botThreadPerms.AttachFiles) missingBotPerms.Add("Attach Files");

            if (missingBotPerms.Count > 0)
                return (false,
                    $"I lack the required permissions in {thread.Mention} (**{thread.Guild.Name}**): {string.Join(", ", missingBotPerms)}.");

            return (true, null);
        }

        if (channel is not SocketTextChannel textChannel)
            return (false, "Tunnels can only be created in text channels or threads.");

        var userPerms = user.GetPermissions(textChannel);
        List<string> missingTextUserPerms = [];

        if (!userPerms.ViewChannel) missingTextUserPerms.Add("View Channel");
        if (!userPerms.ManageMessages) missingTextUserPerms.Add("Manage Messages");
        if (!userPerms.ManageWebhooks) missingTextUserPerms.Add("Manage Webhooks");

        if (missingTextUserPerms.Count > 0)
            return (false,
                $"You lack the required permissions in {textChannel.Mention} (**{textChannel.Guild.Name}**): {string.Join(", ", missingTextUserPerms)}.");

        var textBotUser = textChannel.Guild.CurrentUser;
        if (textBotUser == null)
            return (false, $"Could not resolve bot permissions in **{textChannel.Guild.Name}**.");

        var botPerms = textBotUser.GetPermissions(textChannel);
        List<string> missingTextBotPerms = [];

        if (!botPerms.ViewChannel) missingTextBotPerms.Add("View Channel");
        if (!botPerms.SendMessages) missingTextBotPerms.Add("Send Messages");
        if (!botPerms.ManageWebhooks) missingTextBotPerms.Add("Manage Webhooks");
        if (!botPerms.EmbedLinks) missingTextBotPerms.Add("Embed Links");
        if (!botPerms.AttachFiles) missingTextBotPerms.Add("Attach Files");

        if (missingTextBotPerms.Count > 0)
            return (false,
                $"I lack the required permissions in {textChannel.Mention} (**{textChannel.Guild.Name}**): {string.Join(", ", missingTextBotPerms)}.");

        return (true, null);
    }
}