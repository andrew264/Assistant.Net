using Assistant.Net.Services.Music;
using Assistant.Net.Services.Music.Logic;
using Discord;
using Discord.Interactions;
using Lavalink4NET.Clients;
using Lavalink4NET.Players;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Music;

[CommandContextType(InteractionContextType.Guild)]
[RequireContext(ContextType.Guild)]
public abstract class MusicInteractionModuleBase(MusicService musicService, ILogger logger)
    : InteractionModuleBase<SocketInteractionContext>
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
        await RespondOrFollowupAsync(errorMessage, isError: true).ConfigureAwait(false);
        return (null, true);
    }

    protected async Task RespondOrFollowupAsync(string? text = null, bool ephemeral = false,
        MessageComponent? components = null, AllowedMentions? allowedMentions = null, bool isError = false)
    {
        var effectiveEphemeral = ephemeral || isError;
        var finalAllowedMentions = allowedMentions ?? AllowedMentions.None;

        var flags = components is not null ? MessageFlags.ComponentsV2 : MessageFlags.None;
        var content = components is not null ? null : text;

        if (Context.Interaction.HasResponded)
            await FollowupAsync(content, ephemeral: effectiveEphemeral, components: components,
                allowedMentions: finalAllowedMentions, flags: flags).ConfigureAwait(false);
        else
            await RespondAsync(content, ephemeral: effectiveEphemeral, components: components,
                allowedMentions: finalAllowedMentions, flags: flags).ConfigureAwait(false);
    }

    protected async Task RunPlayerCommandAsync(Func<CustomPlayer, Task<(bool Success, string Message)>> executeAsync,
        Func<PlayerRetrieveStatus, string>? customErrorMessageProvider = null)
    {
        var (player, _) = await GetVerifiedPlayerAsync(customErrorMessageProvider: customErrorMessageProvider)
            .ConfigureAwait(false);

        if (player is null) return;

        await DeferAsync().ConfigureAwait(false);
        var (success, message) = await executeAsync(player).ConfigureAwait(false);
        await RespondOrFollowupAsync(message, !success).ConfigureAwait(false);
    }
}