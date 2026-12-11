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
        var player = Context.User;
        var (gameOpponent, valid) = await GetOpponentAsync(opponent).ConfigureAwait(false);
        if (!valid) return;

        var response = await DeferAndGetResponseAsync().ConfigureAwait(false);
        var result = gameSessionService.StartRpsGame(player, gameOpponent, Context.Channel.Id, response.Id);

        await GameCommandWorkflow.PublishStartAsync(response, result, "Failed to start RPS game.",
            ReportStartErrorAsync, ReportPublishFailureAsync).ConfigureAwait(false);

        Task ReportPublishFailureAsync(Exception ex)
        {
            logger.LogError(ex, "Failed to modify initial RPS message {MessageId} to add components.",
                response.Id);
            return ReportStartErrorAsync(response, "Failed to set up game buttons.");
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
        var player = Context.User;
        var (gameOpponent, valid) = await GetOpponentAsync(opponent).ConfigureAwait(false);
        if (!valid) return;

        var response = await DeferAndGetResponseAsync().ConfigureAwait(false);
        var result = await gameSessionService
            .StartTicTacToeGameAsync(player, gameOpponent, Context.Channel.Id, response.Id).ConfigureAwait(false);

        await GameCommandWorkflow.PublishStartAsync(response, result, "Failed to start Tic Tac Toe game.",
            ReportStartErrorAsync).ConfigureAwait(false);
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
        var player2 = GameCommandWorkflow.ResolveHandCricketOpponent(Context.User, player1Param, player2Param);
        if (player2 is null)
        {
            await RespondAsync("You need to specify an opponent if you are player 1!", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        var response = await DeferAndGetResponseAsync().ConfigureAwait(false);
        var result = gameSessionService.StartHandCricketGame(player1Param, player2, Context.Channel.Id, response.Id);

        await GameCommandWorkflow.PublishStartAsync(response, result, "Failed to start Hand Cricket game.",
            ReportStartErrorAsync).ConfigureAwait(false);
    }

    [ComponentInteraction("hc:*:*:*", true)]
    [RequireContext(ContextType.Guild)]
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

    private async Task<(GameOpponent Opponent, bool IsValid)> GetOpponentAsync(IUser? opponent)
    {
        var (resolvedOpponent, error) = GameCommandWorkflow.ResolveOpponent(Context.Guild, opponent);
        if (error is null) return (resolvedOpponent, true);

        await RespondAsync(error, ephemeral: true).ConfigureAwait(false);
        return (default, false);
    }

    private async Task<IUserMessage> DeferAndGetResponseAsync()
    {
        await DeferAsync().ConfigureAwait(false);
        return await GetOriginalResponseAsync().ConfigureAwait(false);
    }

    private static Task ReportStartErrorAsync(IUserMessage response, string error) =>
        response.ModifyAsync(props => props.Content = error);
}