using Assistant.Net.Services.Music;
using Assistant.Net.Services.Music.Logic;
using Discord;
using Discord.Commands;
using Lavalink4NET.Clients;
using Lavalink4NET.Players;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Music;

public abstract class MusicPrefixModuleBase(MusicService musicService, ILogger logger)
    : ModuleBase<SocketCommandContext>
{
    protected readonly ILogger Logger = logger;
    protected readonly MusicService MusicService = musicService;

    protected async Task<(CustomPlayer? Player, bool IsError)> GetVerifiedPlayerAsync(
        PlayerChannelBehavior channelBehavior = PlayerChannelBehavior.None,
        MemberVoiceStateBehavior memberBehavior = MemberVoiceStateBehavior.Ignore,
        Func<PlayerRetrieveStatus, string>? customErrorMessageProvider = null,
        bool requireCurrentTrack = false)
    {
        var (player, errorMessage) = await MusicService.GetPlayerForCommandAsync(Context.Guild, Context.User,
            Context.Channel,
            channelBehavior, memberBehavior, customErrorMessageProvider, requireCurrentTrack).ConfigureAwait(false);

        if (player is not null) return (player, false);
        await ReplyAsync(errorMessage, allowedMentions: AllowedMentions.None).ConfigureAwait(false);
        return (null, true);
    }

    protected async Task RunPlayerCommandAsync(Func<CustomPlayer, Task<(bool Success, string Message)>> executeAsync,
        Func<PlayerRetrieveStatus, string>? customErrorMessageProvider = null)
    {
        var (player, _) = await GetVerifiedPlayerAsync(customErrorMessageProvider: customErrorMessageProvider)
            .ConfigureAwait(false);

        if (player is null) return;

        var (_, message) = await executeAsync(player).ConfigureAwait(false);
        await ReplyAsync(message).ConfigureAwait(false);
    }
}