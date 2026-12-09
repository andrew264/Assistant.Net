using Assistant.Net.Services.Games;
using Assistant.Net.Services.Games.Logic;
using Assistant.Net.Services.Games.Models;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Games.Interaction;

[Group("game", "Commands related to games.")]
public class GameInteractionModule(
    ILogger<GameInteractionModule> logger,
    GameSessionService gameSessionService
)
    : InteractionModuleBase<SocketInteractionContext>
{
    // --- RPS Command ---
    [SlashCommand("rps", "Play Rock Paper Scissors.")]
    public async Task RpsSlashCommand(
        [Summary(description: "The user you want to play against (optional, defaults to Bot).")]
        IUser? opponent = null)
    {
        var player1 = Context.User;
        var player2 = opponent;

        if (Context.Guild != null && player2 is { IsBot: false })
        {
            var guildUser = Context.Guild.GetUser(player2.Id);
            if (guildUser == null)
            {
                await RespondAsync($"Could not find the specified opponent {player2.Mention} in this server.",
                    ephemeral: true).ConfigureAwait(false);
                return;
            }

            player2 = guildUser;
        }

        await DeferAsync().ConfigureAwait(false);
        var responseMessage = await GetOriginalResponseAsync().ConfigureAwait(false);
        var actualMessageId = responseMessage.Id;

        GameOpponent gameOpponent = player2 is null ? new BotOpponent() : player2;
        var creationResult =
            gameSessionService.StartRpsGame(player1, gameOpponent, Context.Channel.Id, actualMessageId);

        if (creationResult is not GameCreationSucceeded(var component, _))
        {
            var errorMessage = (creationResult as GameCreationError)?.ErrorMessage ?? "Failed to start RPS game.";
            await FollowupAsync(errorMessage, ephemeral: true).ConfigureAwait(false);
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
            logger.LogError(ex, "Failed to modify initial RPS message {MessageId} to add components.", actualMessageId);
            await FollowupAsync("Failed to set up game buttons.", ephemeral: true).ConfigureAwait(false);
        }
    }

    [ComponentInteraction("rps:*:*", true)]
    public async Task HandleRpsButtonAsync(ulong messageId, string choiceString)
    {
        await DeferAsync().ConfigureAwait(false);

        if (!Enum.TryParse<RpsChoice>(choiceString, out var choice) || choice == RpsChoice.None)
        {
            logger.LogWarning("Invalid choice '{ChoiceString}' received for RPS game {MessageId}", choiceString,
                messageId);
            await FollowupAsync("Invalid choice selected.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var updateResult = await gameSessionService.ProcessRpsChoiceAsync(messageId.ToString(), Context.User, choice,
            Context.Guild?.Id ?? 0, PublishRpsUpdateAsync).ConfigureAwait(false);

        if (updateResult is GameUpdateError error)
            await FollowupAsync(error.ErrorMessage, ephemeral: true).ConfigureAwait(false);

        async Task PublishRpsUpdateAsync(MessageComponent component)
        {
            try
            {
                await PublishGameUpdateAsync(component).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to modify message for RPS game {MessageId} after choice.", messageId);
                await FollowupAsync("Game updated.", ephemeral: false).ConfigureAwait(false);
            }
        }
    }

    // --- TicTacToe Command ---
    [SlashCommand("tictactoe", "Play a game of Tic Tac Toe.")]
    public async Task StartTicTacToeGameAsync(
        [Summary(description: "The user you want to play against (optional, defaults to Bot).")]
        SocketUser? opponent = null)
    {
        var player1User = Context.User;
        var player2User = opponent;

        if (Context.Guild != null && player2User is { IsBot: false })
        {
            var guildUser = Context.Guild.GetUser(player2User.Id);
            if (guildUser == null)
            {
                await RespondAsync($"Could not find the specified opponent {player2User.Mention} in this server.",
                    ephemeral: true).ConfigureAwait(false);
                return;
            }

            player2User = guildUser;
        }

        await DeferAsync().ConfigureAwait(false);
        var responseMessage = await GetOriginalResponseAsync().ConfigureAwait(false);
        var actualMessageId = responseMessage.Id;

        GameOpponent gameOpponent = player2User is null ? new BotOpponent() : player2User;
        var creationResult = await gameSessionService
            .StartTicTacToeGameAsync(player1User, gameOpponent, Context.Channel.Id, actualMessageId)
            .ConfigureAwait(false);

        if (creationResult is not GameCreationSucceeded(var component, _))
        {
            var errorMessage = (creationResult as GameCreationError)?.ErrorMessage ??
                               "Failed to start Tic Tac Toe game.";
            await FollowupAsync(errorMessage, ephemeral: true).ConfigureAwait(false);
            return;
        }

        await responseMessage.ModifyAsync(props =>
        {
            props.Content = "";
            props.Components = component;
            props.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    [ComponentInteraction("tictactoe:*:*", true)]
    public async Task HandleTicTacToeButtonAsync(string gameId, string buttonPosition)
    {
        await DeferAsync().ConfigureAwait(false);

        if (!int.TryParse(buttonPosition, out var position) || position < 1 || position > 9)
        {
            logger.LogWarning("Invalid button position '{ButtonPosition}' received for game {GameId}", buttonPosition,
                gameId);
            await FollowupAsync("Invalid move selection.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var (row, col) = TicTacToeGame.IndexToCoords(position);
        var updateResult = await gameSessionService.ProcessTicTacToeMoveAsync(gameId, Context.User, row, col,
            Context.Guild?.Id ?? 0, PublishGameUpdateAsync).ConfigureAwait(false);

        if (updateResult is GameUpdateError error)
            await FollowupAsync(error.ErrorMessage, ephemeral: true).ConfigureAwait(false);
    }

    // --- HandCricket Command ---
    [SlashCommand("handcricket", "Play a game of Hand Cricket.")]
    [RequireContext(ContextType.Guild)]
    public async Task StartHandCricketGameAsync(
        [Summary("player1", "The first player (or yourself).")]
        SocketGuildUser player1Param,
        [Summary("player2", "The second player (optional, defaults to you if player1 is someone else).")]
        SocketGuildUser? player2Param = null)
    {
        SocketGuildUser actualPlayer1;
        SocketGuildUser actualPlayer2;

        if (player2Param == null)
        {
            if (player1Param.Id == Context.User.Id)
            {
                await RespondAsync("You need to specify an opponent if you are player 1!", ephemeral: true)
                    .ConfigureAwait(false);
                return;
            }

            actualPlayer1 = player1Param;
            actualPlayer2 = Context.User as SocketGuildUser ??
                            throw new InvalidOperationException("Cannot get command user for HandCricket.");
        }
        else
        {
            actualPlayer1 = player1Param;
            actualPlayer2 = player2Param;
        }

        await DeferAsync().ConfigureAwait(false);
        var responseMessage = await GetOriginalResponseAsync().ConfigureAwait(false);
        var actualMessageId = responseMessage.Id;

        var creationResult =
            gameSessionService.StartHandCricketGame(actualPlayer1, actualPlayer2, Context.Channel.Id, actualMessageId);

        if (creationResult is not GameCreationSucceeded(var component, _))
        {
            var errorMessage = (creationResult as GameCreationError)?.ErrorMessage ??
                               "Failed to start Hand Cricket game.";
            await FollowupAsync(errorMessage, ephemeral: true).ConfigureAwait(false);
            return;
        }

        await responseMessage.ModifyAsync(props =>
        {
            props.Content = "";
            props.Components = component;
            props.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    [ComponentInteraction("hc:*:*:*", true)]
    public async Task HandleHandCricketInteraction(string gameId, string action, string data)
    {
        await DeferAsync().ConfigureAwait(false);

        var updateResult = await gameSessionService.ProcessHandCricketActionAsync(gameId, Context.User, action, data,
            Context.Guild.Id, PublishGameUpdateAsync).ConfigureAwait(false);

        if (updateResult is GameUpdateError error)
            await FollowupAsync(error.ErrorMessage, ephemeral: true).ConfigureAwait(false);
    }

    private Task PublishGameUpdateAsync(MessageComponent component) =>
        ModifyOriginalResponseAsync(props =>
        {
            props.Content = "";
            props.Components = component;
            props.Flags = MessageFlags.ComponentsV2;
        });
}