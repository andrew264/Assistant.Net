using Lavalink4NET.Players;

namespace Assistant.Net.Services.Music.Logic;

public static class MusicModuleHelpers
{
    internal static string GetVolumePlayerError(PlayerRetrieveStatus status) =>
        status == PlayerRetrieveStatus.BotNotConnected
            ? "I am not connected to a voice channel."
            : GetPlayerRetrieveErrorMessage(status);

    internal static string GetStopPlayerError(PlayerRetrieveStatus status) =>
        status == PlayerRetrieveStatus.BotNotConnected
            ? "I am not playing anything right now."
            : GetPlayerRetrieveErrorMessage(status);

    public static string GetPlayerRetrieveErrorMessage(PlayerRetrieveStatus status) => status switch
    {
        PlayerRetrieveStatus.UserNotInVoiceChannel => "You are not connected to a voice channel.",
        PlayerRetrieveStatus.BotNotConnected => "The bot is currently not connected to a voice channel.",
        PlayerRetrieveStatus.VoiceChannelMismatch => "You must be in the same voice channel as the bot.",
        PlayerRetrieveStatus.PreconditionFailed => "The bot is already connected to a different voice channel.",
        _ => "An unknown error occurred while retrieving the player."
    };
}