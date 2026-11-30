using System.ComponentModel.DataAnnotations.Schema;
using Assistant.Net.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data.Entities;

[Table("GameStats")]
[PrimaryKey(nameof(GuildId), nameof(UserId), nameof(GameType))]
public class GameStatEntity
{
    public ulong GuildId { get; set; }

    public ulong UserId { get; set; }

    public GameType GameType { get; set; }

    public MatchRecord Record { get; set; } = new();
}

[ComplexType]
public class MatchRecord
{
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Ties { get; set; }
    public double Elo { get; set; } = 1000.0;
    [NotMapped] public int TotalMatches => Wins + Losses + Ties;
    [NotMapped] public double WinRate => TotalMatches > 0 ? (double)Wins / TotalMatches * 100.0 : 0.0;
}