using System.Collections.Concurrent;
using Assistant.Net.Data.Enums;
using Assistant.Net.Services.Data;
using Assistant.Net.Services.Games.Logic;
using Assistant.Net.Services.Games.Models;
using Assistant.Net.Utilities;
using Assistant.Net.Utilities.Ui;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Games;

public readonly record struct BotOpponent;

public union GameOpponent(IUser, BotOpponent);

// --- Game Creation Results ---
public closed record GameCreationResult;

public sealed record GameCreationSucceeded(MessageComponent Component, string GameKey) : GameCreationResult;

public closed record GameCreationError(string ErrorMessage) : GameCreationResult;

public sealed record GamePlayersInvalid(string ErrorMessage) : GameCreationError(ErrorMessage);

public sealed record GameCreationFailed(string ErrorMessage) : GameCreationError(ErrorMessage);

// --- Game Update Results ---
public closed record GameUpdateResult;

public closed record GameUpdateCompleted(MessageComponent Component) : GameUpdateResult;

public sealed record GameUpdateSucceeded(MessageComponent Component) : GameUpdateCompleted(Component);

public sealed record GameUpdateEnded(MessageComponent Component) : GameUpdateCompleted(Component);

public closed record GameUpdateError(string ErrorMessage) : GameUpdateResult;

public sealed record GameNotFound(string ErrorMessage) : GameUpdateError(ErrorMessage);

public sealed record NotPlayerTurn(string ErrorMessage) : GameUpdateError(ErrorMessage);

public sealed record InvalidGameMove(string ErrorMessage) : GameUpdateError(ErrorMessage);

public sealed record AlreadyChosen(string ErrorMessage) : GameUpdateError(ErrorMessage);

public sealed record NotPlayerInGame(string ErrorMessage) : GameUpdateError(ErrorMessage);

public sealed record GameUpdateFailed(string ErrorMessage) : GameUpdateError(ErrorMessage);

public class GameSessionService(
    ILogger<GameSessionService> logger,
    GameStatsService gameStatsService,
    DiscordSocketClient client)
{
    private readonly ConcurrentDictionary<string, GameSessionTracker<HandCricketGame>> _activeHandCricketGames = new();
    private readonly ConcurrentDictionary<string, GameSessionTracker<RpsGame>> _activeRpsGames = new();
    private readonly ConcurrentDictionary<string, GameSessionTracker<TicTacToeGame>> _activeTicTacToeGames = new();

    private readonly AsyncKeyedLock<string> _gameLocks = new();

    // --- RPS ---

    public GameCreationResult StartRpsGame(IUser player1, GameOpponent opponent, ulong channelId, ulong messageId)
    {
        var player2 = opponent switch
        {
            IUser user => user,
            BotOpponent => client.CurrentUser
        };

        if (player1.Id == player2.Id)
            return new GamePlayersInvalid("You can't play against yourself!");

        var game = new RpsGame(player1.Id, player1.Username, player1.IsBot, player2.Id, player2.Username,
            player2.IsBot);
        var gameKey = messageId.ToString();
        var component = GameUiFactory.BuildRpsGameComponent(messageId, game);
        if (game.BothPlayersChosen)
            return new GameCreationSucceeded(component, gameKey);

        var tracker = new GameSessionTracker<RpsGame>(game, channelId, messageId);

        if (!_activeRpsGames.TryAdd(gameKey, tracker))
        {
            logger.LogError("[RPS] Failed to add game with MessageId {MessageId} to active games.", messageId);
            return new GameCreationFailed("Sorry, couldn't start the game due to an internal conflict.");
        }

        logger.LogInformation("[RPS] Started game ({MessageId}): {P1} vs {P2}", messageId, player1.Username,
            player2.Username);

        return new GameCreationSucceeded(component, gameKey);
    }

    private async Task ProcessRpsEndOfGame(string gameKey, GameSessionTracker<RpsGame> tracker, ulong guildId)
    {
        if (_activeRpsGames.TryRemove(gameKey, out _))
        {
            var game = tracker.Game;
            logger.LogDebug("[RPS] Game {GameKey} ended. Result: {Result}", gameKey, game.GetResultMessage());

            if (guildId != 0 && game is { P1IsBot: false, P2IsBot: false })
            {
                var winnerId = game.GetWinnerId();
                try
                {
                    if (winnerId == game.Player1Id)
                        await gameStatsService
                            .RecordGameResultAsync(game.Player1Id, game.Player2Id, guildId,
                                GameType.Rps).ConfigureAwait(false);
                    else if (winnerId == game.Player2Id)
                        await gameStatsService
                            .RecordGameResultAsync(game.Player2Id, game.Player1Id, guildId,
                                GameType.Rps).ConfigureAwait(false);
                    else
                        await gameStatsService.RecordGameResultAsync(game.Player1Id, game.Player2Id, guildId,
                            GameType.Rps, true).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to record RPS game stats for Guild {GuildId} ({P1} vs {P2})", guildId,
                        game.Player1Name, game.Player2Name);
                }
            }
        }
    }

    public async Task<GameUpdateResult> ProcessRpsChoiceAsync(string gameKey, IUser user, RpsChoice choice,
        ulong guildId, Func<MessageComponent, Task>? publish = null)
    {
        using var gameLock = await _gameLocks.AcquireAsync(gameKey).ConfigureAwait(false);
        if (!_activeRpsGames.TryGetValue(gameKey, out var tracker))
            return new GameNotFound("This Rock Paper Scissors game has ended or is invalid.");

        var game = tracker.Game;
        tracker.RecordInteraction();

        if (user.Id != game.Player1Id && user.Id != game.Player2Id)
            return new NotPlayerInGame("This isn't your game!");

        if (game.HasChosen(user.Id))
            return new AlreadyChosen("You have already made your choice!");

        if (choice == RpsChoice.None)
        {
            logger.LogWarning("[RPS] Invalid choice '{ChoiceString}' received for game {GameKey}", choice, gameKey);
            return new InvalidGameMove("Invalid choice selected.");
        }

        if (!game.MakeChoice(user.Id, choice))
        {
            logger.LogWarning("[RPS] Failed to make choice for user {User} in game {GameKey}", user.Username, gameKey);
            return new GameUpdateFailed("Failed to register your choice.");
        }

        var messageId = ulong.Parse(gameKey);

        if (!game.BothPlayersChosen)
            return await PublishUpdateAsync(
                new GameUpdateSucceeded(GameUiFactory.BuildRpsGameComponent(messageId, game)),
                publish).ConfigureAwait(false);

        await ProcessRpsEndOfGame(gameKey, tracker, guildId).ConfigureAwait(false);
        return await PublishUpdateAsync(new GameUpdateEnded(GameUiFactory.BuildRpsGameComponent(messageId, game)),
            publish).ConfigureAwait(false);
    }

    public bool IsRpsGameActive(string gameKey) => _activeRpsGames.ContainsKey(gameKey);

    // --- Tic Tac Toe ---

    public async Task<GameCreationResult> StartTicTacToeGameAsync(IUser player1User, GameOpponent opponent,
        ulong channelId,
        ulong messageId)
    {
        var player2User = opponent switch
        {
            IUser user when user.Id == player1User.Id => client.CurrentUser,
            IUser user => user,
            BotOpponent => client.CurrentUser
        };

        if (player1User.IsBot && player2User.IsBot)
            return new GamePlayersInvalid("Two bots can't play Tic Tac Toe against each other!");

        var gameId = Guid.NewGuid().ToString();
        IUser playerX, playerO;
        if (Random.Shared.Next(2) == 0)
        {
            playerX = player1User;
            playerO = player2User;
        }
        else
        {
            playerX = player2User;
            playerO = player1User;
        }

        var game = new TicTacToeGame(playerX.Id, playerX.Username, playerX.IsBot, playerO.Id, playerO.Username,
            playerO.IsBot, gameId);
        await PlayTicTacToeBotTurnAsync(game).ConfigureAwait(false);
        var component = GameUiFactory.BuildTicTacToeComponent(game);
        var tracker = new GameSessionTracker<TicTacToeGame>(game, channelId, messageId);

        if (!_activeTicTacToeGames.TryAdd(gameId, tracker))
        {
            logger.LogError("[TTT] Failed to add new game with ID {GameId} to active games.", gameId);
            return new GameCreationFailed("Sorry, couldn't start the game due to an internal error.");
        }

        logger.LogInformation("[TTT] Started game {GameId}: {PlayerX} (X) vs {PlayerO} (O)", gameId, playerX.Username,
            playerO.Username);

        return new GameCreationSucceeded(component, gameId);
    }

    public async Task<GameUpdateResult> ProcessTicTacToeMoveAsync(string gameId, IUser user, int row, int col,
        ulong guildId, Func<MessageComponent, Task>? publish = null)
    {
        using var gameLock = await _gameLocks.AcquireAsync(gameId).ConfigureAwait(false);
        if (!_activeTicTacToeGames.TryGetValue(gameId, out var tracker))
            return new GameNotFound("This game session has expired or is invalid.");

        var game = tracker.Game;
        tracker.RecordInteraction();

        if (!game.IsPlayerInGame(user.Id))
            return new NotPlayerInGame("You are not part of this game.");
        if (!game.IsPlayerTurn(user.Id))
            return new NotPlayerTurn($"It's not your turn! Wait for {game.CurrentPlayerMention}.");

        if (!game.MakeMove(row, col))
            return new InvalidGameMove("That spot is already taken!");

        await PlayTicTacToeBotTurnAsync(game).ConfigureAwait(false);

        var component = GameUiFactory.BuildTicTacToeComponent(game);

        if (!game.IsGameOver)
            return await PublishUpdateAsync(new GameUpdateSucceeded(component), publish).ConfigureAwait(false);

        _activeTicTacToeGames.TryRemove(game.GameId, out _);
        await ProcessTicTacToeEndOfGame(game, guildId).ConfigureAwait(false);
        logger.LogInformation("[TTT] Game {GameId} ended. Result: {Result}", game.GameId, game.Result);

        return await PublishUpdateAsync(new GameUpdateEnded(component), publish).ConfigureAwait(false);
    }

    private async Task PlayTicTacToeBotTurnAsync(TicTacToeGame game)
    {
        if (game is not { IsGameOver: false, CurrentPlayerIsBot: true }) return;

        var move = await game.GetBestMoveAsync().ConfigureAwait(false);
        if (move is { } coords)
            game.MakeMove(coords.row, coords.col);
        else
            logger.LogError("[TTT] Bot failed to determine a move in game {GameId} when it should have.", game.GameId);
    }

    private async Task ProcessTicTacToeEndOfGame(TicTacToeGame game, ulong guildId)
    {
        if (guildId == 0 || game.P1IsBot || game.P2IsBot) return;

        try
        {
            var recordTask = game.Result switch
            {
                GameResultState.XWins => gameStatsService.RecordGameResultAsync(game.Player1Id, game.Player2Id, guildId,
                    GameType.TicTacToe),
                GameResultState.OWins => gameStatsService.RecordGameResultAsync(game.Player2Id, game.Player1Id, guildId,
                    GameType.TicTacToe),
                GameResultState.Tie => gameStatsService.RecordGameResultAsync(game.Player1Id, game.Player2Id, guildId,
                    GameType.TicTacToe, true),
                _ => Task.CompletedTask
            };
            await recordTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to record game stats for TTT game {GameId} in guild {GuildId}", game.GameId,
                guildId);
        }
    }

    public bool IsTicTacToeGameActive(string gameKey) => _activeTicTacToeGames.ContainsKey(gameKey);

    // --- Hand Cricket ---

    public GameCreationResult StartHandCricketGame(IUser player1, IUser player2, ulong channelId, ulong messageId)
    {
        if (player1.Id == player2.Id)
            return new GamePlayersInvalid("You can't play against yourself!");
        if (player1.IsBot || player2.IsBot)
            return new GamePlayersInvalid("Bots cannot play Hand Cricket!");

        var game = new HandCricketGame(player1.Id, player1.Username, player2.Id, player2.Username);
        var component = GameUiFactory.BuildHandCricketComponent(game);
        var tracker = new GameSessionTracker<HandCricketGame>(game, channelId, messageId);

        if (!_activeHandCricketGames.TryAdd(game.GameId, tracker))
        {
            logger.LogError("[HC] Failed to add game {GameId} to active dictionary.", game.GameId);
            return new GameCreationFailed("Failed to start the game due to a conflict. Please try again.");
        }

        logger.LogInformation("[HC] Started game {GameId}: {P1} vs {P2} in Channel {ChannelId}", game.GameId,
            player1.Username, player2.Username, channelId);

        return new GameCreationSucceeded(component, game.GameId);
    }

    public async Task<GameUpdateResult> ProcessHandCricketActionAsync(string gameId, IUser user, string action,
        string data, ulong guildId, Func<MessageComponent, Task>? publish = null)
    {
        using var gameLock = await _gameLocks.AcquireAsync(gameId).ConfigureAwait(false);
        if (!_activeHandCricketGames.TryGetValue(gameId, out var tracker))
            return new GameNotFound("This Hand Cricket game has ended or is invalid.");

        var game = tracker.Game;
        tracker.RecordInteraction();

        if (user.Id != game.Player1Id && user.Id != game.Player2Id)
            return new NotPlayerInGame("This isn't your game!");

        string? userVisibleErrorMessage = null;

        switch (action)
        {
            case "toss_eo":
                if (game.CurrentPhase == HandCricketPhase.TossSelectEvenOdd)
                {
                    var choice = data == "even" ? EvenOddChoice.Even : EvenOddChoice.Odd;
                    game.SetTossEvenOddPreference(user.Id, choice);
                }
                else
                {
                    userVisibleErrorMessage = "It's not time to choose Even/Odd.";
                }

                break;
            case "toss_num":
                if (game.CurrentPhase == HandCricketPhase.TossSelectNumber)
                {
                    if (int.TryParse(data, out var tossNum))
                    {
                        if (!game.SetTossNumber(user.Id, tossNum))
                        {
                            userVisibleErrorMessage =
                                "You've already selected a number for the toss, or it's not the right time/valid number.";
                        }
                        else
                        {
                            if (game.CurrentTossChoices is { Player1Number: not null, Player2Number: not null })
                                game.ResolveToss();
                        }
                    }
                    else
                    {
                        userVisibleErrorMessage = "Invalid number format for toss.";
                    }
                }
                else
                {
                    userVisibleErrorMessage = "It's not time to choose a number for the toss.";
                }

                break;
            case "batbowl":
                if (game.CurrentPhase == HandCricketPhase.TossSelectBatBowl)
                {
                    if (user.Id != game.TossWinnerId)
                    {
                        userVisibleErrorMessage = "Only the toss winner can choose.";
                    }
                    else
                    {
                        var choseBat = data == "bat";
                        game.SetBatOrBowlChoice(user.Id, choseBat);
                    }
                }
                else
                {
                    userVisibleErrorMessage = "It's not time to choose Bat/Bowl.";
                }

                break;
            case "play_num":
                if (game.CurrentPhase is HandCricketPhase.Inning1Batting or HandCricketPhase.Inning2Batting)
                {
                    if (int.TryParse(data, out var gameNum))
                    {
                        if (!game.SetGameNumber(user.Id, gameNum))
                        {
                            userVisibleErrorMessage =
                                "You've already selected a number for this turn, or it's not the right time/valid number.";
                        }
                        else
                        {
                            if (game.BothPlayersSelectedGameNumber())
                            {
                                var gameOver = game.ResolveTurn();
                                if (gameOver)
                                {
                                    _activeHandCricketGames.TryRemove(game.GameId, out _);
                                    await ProcessHandCricketEndOfGame(game, guildId).ConfigureAwait(false);
                                    logger.LogInformation("[HC] Game {GameId} finished.", game.GameId);

                                    return await PublishUpdateAsync(
                                            new GameUpdateEnded(GameUiFactory.BuildHandCricketComponent(game)), publish)
                                        .ConfigureAwait(false);
                                }
                            }
                        }
                    }
                    else
                    {
                        userVisibleErrorMessage = "Invalid number format for play.";
                    }
                }
                else
                {
                    userVisibleErrorMessage = "It's not time to select a number for the game.";
                }

                break;
            default:
                logger.LogWarning("[HC] Unknown action '{Action}' for game {GameId}", action, gameId);
                userVisibleErrorMessage = "Unknown action.";
                break;
        }

        if (!string.IsNullOrEmpty(userVisibleErrorMessage))
            return new GameUpdateFailed(userVisibleErrorMessage);

        return await PublishUpdateAsync(new GameUpdateSucceeded(GameUiFactory.BuildHandCricketComponent(game)),
            publish).ConfigureAwait(false);
    }

    private async Task ProcessHandCricketEndOfGame(HandCricketGame game, ulong guildId)
    {
        if (guildId == 0) return;

        ulong winnerId;
        ulong loserId;
        var isTie = false;

        if (game.Player1Score > game.Player2Score)
        {
            winnerId = game.Player1Id;
            loserId = game.Player2Id;
        }
        else if (game.Player2Score > game.Player1Score)
        {
            winnerId = game.Player2Id;
            loserId = game.Player1Id;
        }
        else
        {
            winnerId = game.Player1Id;
            loserId = game.Player2Id;
            isTie = true;
        }

        try
        {
            await gameStatsService
                .RecordGameResultAsync(winnerId, loserId, guildId, GameType.HandCricket, isTie)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to record game stats for HC game {GameId} in guild {GuildId}", game.GameId,
                guildId);
        }
    }

    public bool IsHandCricketGameActive(string gameKey) => _activeHandCricketGames.ContainsKey(gameKey);

    private static async Task<GameUpdateResult> PublishUpdateAsync(GameUpdateCompleted result,
        Func<MessageComponent, Task>? publish)
    {
        // Callers publish under the game lock so an earlier move cannot overwrite a later one.
        if (publish is not null)
            await publish(result.Component).ConfigureAwait(false);

        return result;
    }

    public Task<List<GameSessionTracker<RpsGame>>> GetAndRemoveExpiredRpsGamesAsync(TimeSpan timeout) =>
        GetAndRemoveExpiredGamesAsync(_activeRpsGames, timeout);

    public Task<List<GameSessionTracker<TicTacToeGame>>> GetAndRemoveExpiredTicTacToeGamesAsync(TimeSpan timeout) =>
        GetAndRemoveExpiredGamesAsync(_activeTicTacToeGames, timeout);

    public Task<List<GameSessionTracker<HandCricketGame>>> GetAndRemoveExpiredHandCricketGamesAsync(TimeSpan timeout) =>
        GetAndRemoveExpiredGamesAsync(_activeHandCricketGames, timeout);

    private async Task<List<GameSessionTracker<T>>> GetAndRemoveExpiredGamesAsync<T>(
        ConcurrentDictionary<string, GameSessionTracker<T>> games, TimeSpan timeout)
    {
        var expired = new List<GameSessionTracker<T>>();
        var cutoffTime = DateTimeOffset.UtcNow - timeout;

        foreach (var entry in games)
        {
            using var gameLock = await _gameLocks.AcquireAsync(entry.Key).ConfigureAwait(false);
            if (entry.Value.LastInteractionTime < cutoffTime && games.TryRemove(entry))
                expired.Add(entry.Value);
        }

        return expired;
    }
}