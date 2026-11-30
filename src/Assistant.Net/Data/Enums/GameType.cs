using Discord.Interactions;
using NpgsqlTypes;

namespace Assistant.Net.Data.Enums;

[PgName("game_type")]
public enum GameType
{
    [ChoiceDisplay("Tic-Tac-Toe")] TicTacToe = 0,
    [ChoiceDisplay("Rock Paper Scissors")] Rps = 1,
    [ChoiceDisplay("Hand Cricket")] HandCricket = 2
}