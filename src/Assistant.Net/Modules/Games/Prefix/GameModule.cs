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
        var player = Context.User;
        var (gameOpponent, valid) = await GetOpponentAsync(opponent).ConfigureAwait(false);
        if (!valid) return;

        var response = await ReplyAsync("Starting Rock Paper Scissors...").ConfigureAwait(false);
        var result = gameSessionService.StartRpsGame(player, gameOpponent, Context.Channel.Id, response.Id);

        await GameCommandWorkflow.PublishStartAsync(response, result, "Failed to start RPS game.",
            ReportStartErrorAsync, ReportPublishFailureAsync).ConfigureAwait(false);

        Task ReportPublishFailureAsync(Exception ex)
        {
            logger.LogError(ex, "[Prefix RPS] Failed to modify initial message {MessageId} to add components.",
                response.Id);
            return ReportStartErrorAsync(response, "Failed to set up game buttons.");
        }
    }

    [Command("tictactoe", RunMode = RunMode.Async)]
    [Alias("ttt")]
    [Summary("Play Tic Tac Toe with another user or the bot.")]
    public async Task TicTacToePrefixCommand([Remainder] IUser? opponent = null)
    {
        var player = Context.User;
        var (gameOpponent, valid) = await GetOpponentAsync(opponent).ConfigureAwait(false);
        if (!valid) return;

        var response = await ReplyAsync("Starting Tic Tac Toe...").ConfigureAwait(false);
        var result = await gameSessionService
            .StartTicTacToeGameAsync(player, gameOpponent, Context.Channel.Id, response.Id).ConfigureAwait(false);

        await GameCommandWorkflow.PublishStartAsync(response, result, "Failed to start Tic Tac Toe game.",
            ReportStartErrorAsync).ConfigureAwait(false);
    }

    [Command("handcricket", RunMode = RunMode.Async)]
    [Alias("hc")]
    [Summary("Play Hand Cricket with another user.")]
    [RequireContext(ContextType.Guild)]
    public async Task HandCricketPrefixCommand(IGuildUser player1Param, IGuildUser? player2Param = null)
    {
        var player2 = GameCommandWorkflow.ResolveHandCricketOpponent(Context.User, player1Param, player2Param);
        if (player2 is null)
        {
            await ReplyAsync("You need to specify an opponent!")
                .ConfigureAwait(false);
            return;
        }

        var response = await ReplyAsync("Starting Hand Cricket...").ConfigureAwait(false);
        var result = gameSessionService.StartHandCricketGame(player1Param, player2, Context.Channel.Id, response.Id);

        await GameCommandWorkflow.PublishStartAsync(response, result, "Failed to start Hand Cricket game.",
            ReportStartErrorAsync).ConfigureAwait(false);
    }

    private async Task<(GameOpponent Opponent, bool IsValid)> GetOpponentAsync(IUser? opponent)
    {
        var (resolvedOpponent, error) = GameCommandWorkflow.ResolveOpponent(Context.Guild, opponent);
        if (error is null) return (resolvedOpponent, true);

        await ReplyAsync(error).ConfigureAwait(false);
        return (default, false);
    }

    private static Task ReportStartErrorAsync(IUserMessage message, string error) =>
        message.ModifyAsync(props => props.Content = error);
}