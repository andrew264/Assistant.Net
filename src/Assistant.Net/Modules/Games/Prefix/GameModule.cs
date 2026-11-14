using Assistant.Net.Services.Games;
using Discord;
using Discord.Commands;
using Microsoft.Extensions.Logging;
using RunMode = Discord.Commands.RunMode;

namespace Assistant.Net.Modules.Games.Prefix;

public class GameModule(
    ILogger<GameModule> logger,
    GameSessionService gameSessionService
) : ModuleBase<SocketCommandContext>
{
    [Command("rps", RunMode = RunMode.Async)]
    [Alias("rockpaperscissors")]
    [Summary("Play Rock Paper Scissors with another user or the bot.")]
    public async Task RpsPrefixCommand([Remainder] IUser? opponent = null)
    {
        var player1 = Context.User;
        var player2 = opponent;

        if (Context.Guild != null && player2 is { IsBot: false })
        {
            var guildUser = Context.Guild.GetUser(player2.Id);
            if (guildUser == null)
            {
                await ReplyAsync($"Could not find the specified opponent {player2.Mention} in this server.")
                    .ConfigureAwait(false);
                return;
            }

            player2 = guildUser;
        }

        var responseMessage = await ReplyAsync("Starting Rock Paper Scissors...").ConfigureAwait(false);
        var messageId = responseMessage.Id;

        GameOpponent gameOpponent = player2 is null ? new BotOpponent() : player2;
        var creationResult =
            gameSessionService.StartRpsGame(player1, gameOpponent, Context.Channel.Id, messageId,
                Context.Guild?.Id ?? 0);

        if (creationResult is not GameCreationSucceeded(var component, var gameKey))
        {
            var errorMessage = (creationResult as GameCreationError)?.ErrorMessage ?? "Failed to start RPS game.";
            await responseMessage.ModifyAsync(props => props.Content = errorMessage).ConfigureAwait(false);
            return;
        }

        try
        {
            await responseMessage.ModifyAsync(props =>
            {
                props.Content = "";
                props.Components = component;
                props.Flags = MessageFlags.ComponentsV2;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[Prefix RPS] Failed to modify initial message {MessageId} to add components.",
                messageId);
            await responseMessage.ModifyAsync(props => props.Content = "Failed to set up game buttons.")
                .ConfigureAwait(false);
            return;
        }

        var game = gameSessionService.GetRpsGame(gameKey);
        if (game is { BothPlayersChosen: true })
        {
            var updateResult = await gameSessionService.ProcessRpsChoiceAsync(gameKey, player1,
                game.GetChoice(player1.Id), Context.Guild?.Id ?? 0).ConfigureAwait(false);
            if (updateResult is GameUpdateEnded(var endComponent))
                await responseMessage.ModifyAsync(props =>
                {
                    props.Content = "";
                    props.Components = endComponent;
                    props.Flags = MessageFlags.ComponentsV2;
                }).ConfigureAwait(false);
        }
    }

    [Command("tictactoe", RunMode = RunMode.Async)]
    [Alias("ttt")]
    [Summary("Play Tic Tac Toe with another user or the bot.")]
    public async Task TicTacToePrefixCommand([Remainder] IUser? opponent = null)
    {
        var player1User = Context.User;
        var player2User = opponent;

        if (Context.Guild != null && player2User is { IsBot: false })
        {
            var guildUser = Context.Guild.GetUser(player2User.Id);
            if (guildUser == null)
            {
                await ReplyAsync($"Could not find the specified opponent {player2User.Mention} in this server.")
                    .ConfigureAwait(false);
                return;
            }

            player2User = guildUser;
        }

        var responseMessage = await ReplyAsync("Starting Tic Tac Toe...").ConfigureAwait(false);

        GameOpponent gameOpponent = player2User is null ? new BotOpponent() : player2User;
        var creationResult =
            gameSessionService.StartTicTacToeGame(player1User, gameOpponent, Context.Channel.Id, responseMessage.Id);

        if (creationResult is not GameCreationSucceeded(var component, var gameKey))
        {
            var errorMessage = (creationResult as GameCreationError)?.ErrorMessage ??
                               "Failed to start Tic Tac Toe game.";
            await responseMessage.ModifyAsync(props => props.Content = errorMessage).ConfigureAwait(false);
            return;
        }

        await responseMessage.ModifyAsync(props =>
        {
            props.Content = "";
            props.Components = component;
            props.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);

        var game = gameSessionService.GetTicTacToeGame(gameKey);
        if (game is { IsGameOver: false, CurrentPlayerIsBot: true })
        {
            var botMove = await game.GetBestMoveAsync().ConfigureAwait(false);
            if (botMove.HasValue)
            {
                var (row, col) = botMove.Value;
                var updateResult = await gameSessionService.ProcessTicTacToeMoveAsync(gameKey,
                    Context.Client.CurrentUser, row, col, Context.Guild?.Id ?? 0).ConfigureAwait(false);
                if (updateResult is GameUpdateCompleted(var updatedComponent))
                    await responseMessage.ModifyAsync(props =>
                    {
                        props.Content = "";
                        props.Components = updatedComponent;
                        props.Flags = MessageFlags.ComponentsV2;
                    }).ConfigureAwait(false);
            }
        }
    }

    [Command("handcricket", RunMode = RunMode.Async)]
    [Alias("hc")]
    [Summary("Play Hand Cricket with another user.")]
    [RequireContext(ContextType.Guild)]
    public async Task HandCricketPrefixCommand(IGuildUser player1Param, IGuildUser? player2Param = null)
    {
        IGuildUser actualPlayer1;
        IGuildUser actualPlayer2;

        if (player2Param == null)
        {
            if (player1Param.Id == Context.User.Id)
            {
                await ReplyAsync("You need to specify an opponent!").ConfigureAwait(false);
                return;
            }

            actualPlayer1 = player1Param;
            actualPlayer2 = Context.User as IGuildUser ??
                            throw new InvalidOperationException("Cannot get command user for HandCricket.");
        }
        else
        {
            actualPlayer1 = player1Param;
            actualPlayer2 = player2Param;
        }

        var responseMessage = await ReplyAsync("Starting Hand Cricket...").ConfigureAwait(false);

        var creationResult =
            gameSessionService.StartHandCricketGame(actualPlayer1, actualPlayer2, Context.Channel.Id,
                responseMessage.Id);

        if (creationResult is not GameCreationSucceeded(var component, _))
        {
            var errorMessage = (creationResult as GameCreationError)?.ErrorMessage ??
                               "Failed to start Hand Cricket game.";
            await responseMessage.ModifyAsync(props => props.Content = errorMessage).ConfigureAwait(false);
            return;
        }

        await responseMessage.ModifyAsync(props =>
        {
            props.Content = "";
            props.Components = component;
            props.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }
}