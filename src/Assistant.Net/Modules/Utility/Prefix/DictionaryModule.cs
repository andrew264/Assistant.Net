using Assistant.Net.Services.ExternalApis;
using Assistant.Net.Utilities;
using Discord;
using Discord.Commands;

namespace Assistant.Net.Modules.Utility.Prefix;

public class DictionaryModule(UrbanDictionaryService urbanService)
    : ModuleBase<SocketCommandContext>
{
    [Command("define", RunMode = RunMode.Async)]
    [Alias("def", "dictionary", "dict")]
    [Summary("Define a word using Urban Dictionary.")]
    public async Task DefinePrefixAsync([Remainder] string? word = null)
    {
        var (components, error) = await DictionaryUtils.LookupDefinitionAsync(urbanService, word, Context.User.Id)
            .ConfigureAwait(false);

        if (error is not null)
            await ReplyAsync(error, allowedMentions: AllowedMentions.None).ConfigureAwait(false);
        else
            await ReplyAsync(components: components, allowedMentions: AllowedMentions.None,
                flags: MessageFlags.ComponentsV2).ConfigureAwait(false);
    }
}