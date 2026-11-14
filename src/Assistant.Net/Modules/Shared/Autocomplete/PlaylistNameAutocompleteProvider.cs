using Assistant.Net.Services.Data;
using Assistant.Net.Utilities;
using Discord;
using Discord.Interactions;
using Microsoft.Extensions.DependencyInjection;

namespace Assistant.Net.Modules.Shared.Autocomplete;

public class PlaylistNameAutocompleteProvider : AutocompleteHandler
{
    public override async Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext context,
        IAutocompleteInteraction autocompleteInteraction,
        IParameterInfo parameter,
        IServiceProvider services)
    {
        if (context.Guild == null) return AutocompletionResult.FromSuccess();

        var playlistService = services.GetRequiredService<PlaylistService>();
        var currentInput = autocompleteInteraction.Data.Current.Value as string ?? "";

        var playlistNames = await playlistService
            .SearchUserPlaylistNamesAsync(context.User.Id, context.Guild.Id, currentInput)
            .ConfigureAwait(false);

        var choices = playlistNames
            .Select(name => new AutocompleteResult(name.Truncate(100), name));

        return AutocompletionResult.FromSuccess(choices);
    }
}