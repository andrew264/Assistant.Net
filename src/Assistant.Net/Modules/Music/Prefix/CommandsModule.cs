using Assistant.Net.Services.Music;
using Assistant.Net.Services.Music.Logic;
using Discord;
using Discord.Commands;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Modules.Music.Prefix;

public class CommandsModule(MusicService musicService, ILogger<CommandsModule> logger)
    : MusicPrefixModuleBase(musicService, logger)
{
    [Command("skip")]
    [Alias("s")]
    [Summary("Skip songs that are in queue")]
    public Task SkipPrefixAsync([Summary("The index of the song in the queue to skip.")] int index = 0) =>
        RunPlayerCommandAsync(async player =>
        {
            var (success, _, message) = await MusicService.SkipTrackAsync(player, Context.User, index)
                .ConfigureAwait(false);
            return (success, message);
        });

    [Command("loop")]
    [Alias("l")]
    [Summary("Toggles looping for the current song or the entire queue.")]
    public Task LoopPrefixAsync() =>
        RunPlayerCommandAsync(player => Task.FromResult((true, MusicService.ToggleLoopMode(player, Context.User))));

    [Command("volume")]
    [Alias("vol")]
    [Summary("Sets or displays the player volume (0-200%).")]
    public Task VolumePrefixAsync([Summary("The volume to set (0-200).")] int? volume = null) =>
        RunPlayerCommandAsync(player => MusicService.GetOrSetVolumeAsync(player, Context.User, volume),
            MusicModuleHelpers.GetVolumePlayerError);

    [Command("stop")]
    [Alias("leave", "disconnect", "dc")]
    [Summary("Stops the music, clears the queue, and disconnects the bot.")]
    public async Task StopPrefixAsync()
    {
        var (player, _) =
            await GetVerifiedPlayerAsync(customErrorMessageProvider: MusicModuleHelpers.GetStopPlayerError)
                .ConfigureAwait(false);
        if (player is null) return;

        await MusicService.StopPlaybackAsync(player, Context.User).ConfigureAwait(false);
        await ReplyAsync("Thanks for Listening.").ConfigureAwait(false);
        await Context.Message.AddReactionAsync(new Emoji("👋")).ConfigureAwait(false);
    }

    [Command("skipto")]
    [Alias("st")]
    [Summary("Skips to a specific song in the queue.")]
    public Task SkipToPrefixAsync([Summary("The index of the song to skip to.")] int index = 0) =>
        RunPlayerCommandAsync(player => MusicService.SkipToTrackAsync(player, Context.User, index));

    [Command("seek")]
    [Summary("Seeks to a specific time in the current song.")]
    public Task SeekPrefixAsync([Summary("Time to seek to in MM:SS format")] string time = "0") =>
        RunPlayerCommandAsync(player => MusicService.SeekAsync(player, Context.User, time));
}