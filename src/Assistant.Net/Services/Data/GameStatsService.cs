using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Data.Repositories.Interfaces;
using Assistant.Net.Utilities;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Data;

public class GameStatsService(
    IUnitOfWorkFactory uowFactory,
    ILogger<GameStatsService> logger)
{
    private const double KFactor = 32.0;
    private readonly AsyncKeyedLock<(ulong GuildId, GameType GameType)> _ratingLocks = new();

    public async Task<List<GameStatEntity>> GetUserGuildStatsAsync(ulong userId, ulong guildId)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.GameStats.GetUserGuildStatsAsync(userId, guildId).ConfigureAwait(false);
    }

    public async Task<List<GameStatEntity>> GetLeaderboardAsync(ulong guildId, GameType gameType, int limit)
    {
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
        return await uow.GameStats.GetLeaderboardAsync(guildId, gameType, limit).ConfigureAwait(false);
    }

    private static double CalculateExpectedScore(double ratingA, double ratingB) =>
        1.0 / (1.0 + Math.Pow(10.0, (ratingB - ratingA) / 400.0));

    public async Task RecordGameResultAsync(ulong winnerId, ulong loserId, ulong guildId, GameType gameType,
        bool isTie = false)
    {
        if (winnerId == loserId && !isTie)
        {
            logger.LogWarning(
                "Winner and loser are the same ({PlayerId}) but not a tie for {GameType} in Guild {GuildId}. Skipping stats recording.",
                winnerId, gameType, guildId);
            return;
        }

        using var ratingLock = await _ratingLocks.AcquireAsync((guildId, gameType)).ConfigureAwait(false);
        await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);

        try
        {
            var stats = await uow.GameStats.GetOrCreateStatsAsync(guildId, gameType, [winnerId, loserId])
                .ConfigureAwait(false);

            var winnerRecord = stats[winnerId].Record;
            var loserRecord = stats[loserId].Record;

            var player1Score = isTie ? 0.5 : 1.0;
            var player2Score = 1.0 - player1Score;

            var expectedP1 = CalculateExpectedScore(winnerRecord.Elo, loserRecord.Elo);
            var expectedP2 = CalculateExpectedScore(loserRecord.Elo, winnerRecord.Elo);

            winnerRecord.Elo += KFactor * (player1Score - expectedP1);
            loserRecord.Elo += KFactor * (player2Score - expectedP2);

            if (isTie)
            {
                winnerRecord.Ties++;
                loserRecord.Ties++;
            }
            else
            {
                winnerRecord.Wins++;
                loserRecord.Losses++;
            }

            await uow.SaveChangesAsync().ConfigureAwait(false);
            logger.LogInformation("Recorded {Result} for {GameType} in {GuildId}. P1: {P1}, P2: {P2}",
                isTie ? "Tie" : "Win", gameType, guildId, winnerId, loserId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Failed to record game result for {GameType} (Guild {GuildId}, Winner={WinnerId}, Loser={LoserId})",
                gameType, guildId, winnerId, loserId);
        }
    }
}