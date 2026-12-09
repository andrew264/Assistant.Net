using Assistant.Net.Services.Games;
using Discord;
using Discord.WebSocket;

namespace Assistant.Net.Modules.Games;

internal static class GameCommandWorkflow
{
    internal static (GameOpponent Opponent, string? ErrorMessage) ResolveOpponent(SocketGuild? guild, IUser? opponent)
    {
        if (opponent is null) return (new BotOpponent(), null);
        if (guild is null || opponent.IsBot) return (opponent, null);

        var member = guild.GetUser(opponent.Id);
        return member is null
            ? (default, $"Could not find the specified opponent {opponent.Mention} in this server.")
            : ((GameOpponent)member, null);
    }

    internal static TUser? ResolveHandCricketOpponent<TUser>(IUser requester, TUser player1, TUser? player2)
        where TUser : class, IGuildUser
    {
        if (player2 is not null) return player2;
        if (player1.Id == requester.Id) return null;

        return requester as TUser
               ?? throw new InvalidOperationException("Cannot get command user for HandCricket.");
    }

    internal static async Task PublishStartAsync(
        IUserMessage message, GameCreationResult result, string fallbackError,
        Func<IUserMessage, string, Task> reportErrorAsync,
        Func<Exception, Task>? reportPublishFailureAsync = null)
    {
        if (result is not GameCreationSucceeded(var component, _))
        {
            var error = (result as GameCreationError)?.ErrorMessage ?? fallbackError;
            await reportErrorAsync(message, error).ConfigureAwait(false);
            return;
        }

        try
        {
            await message.ModifyAsync(props =>
            {
                props.Content = "";
                props.Components = component;
                props.Flags = MessageFlags.ComponentsV2;
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (reportPublishFailureAsync is not null)
        {
            await reportPublishFailureAsync(ex).ConfigureAwait(false);
        }
    }
}