using Assistant.Net.Services.Music;
using Assistant.Net.Services.Music.Logic;
using Discord;
using Discord.Interactions;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Music.Interaction;

[CommandContextType(InteractionContextType.Guild)]
public class CommandsInteractionModule(MusicService musicService, ILogger<CommandsInteractionModule> logger)
    : MusicInteractionModuleBase(musicService, logger)
{
    [SlashCommand("skip", "Skip songs that are in queue")]
    public Task SkipAsync([Summary(description: "The index of the song in the queue to skip.")] int index = 0) =>
        RunPlayerCommandAsync(async player =>
        {
            var (success, _, message) = await MusicService.SkipTrackAsync(player, Context.User, index)
                .ConfigureAwait(false);
            return (success, message);
        });

    [SlashCommand("loop", "Loops the current song or the entire queue.")]
    public Task LoopAsync() =>
        RunPlayerCommandAsync(player => Task.FromResult((true, MusicService.ToggleLoopMode(player, Context.User))));

    [SlashCommand("volume", "Sets the player volume (0 - 200%)")]
    public Task VolumeAsync([Summary(description: "Volume to set [0 - 200] %")] int? volume = null) =>
        RunPlayerCommandAsync(player => MusicService.GetOrSetVolumeAsync(player, Context.User, volume),
            MusicModuleHelpers.GetVolumePlayerError);

    [SlashCommand("stop", "Stops the music and disconnects the bot from the voice channel")]
    public async Task StopAsync()
    {
        var (player, _) =
            await GetVerifiedPlayerAsync(customErrorMessageProvider: MusicModuleHelpers.GetStopPlayerError)
                .ConfigureAwait(false);
        if (player is null) return;

        await DeferAsync().ConfigureAwait(false);
        await MusicService.StopPlaybackAsync(player, Context.User).ConfigureAwait(false);
        await RespondOrFollowupAsync("Thanks for Listening").ConfigureAwait(false);
    }

    [SlashCommand("skipto", "Skips to a specific song in the queue")]
    public Task SkipToAsync([Summary(description: "Index of the song to skip to")] int index = 0) =>
        RunPlayerCommandAsync(player => MusicService.SkipToTrackAsync(player, Context.User, index));

    [SlashCommand("seek", "Seeks to a specific time in the current song.")]
    public Task Seek([Summary(description: "Time to seek to in MM:SS format")] string time = "0") =>
        RunPlayerCommandAsync(player => MusicService.SeekAsync(player, Context.User, time));
}