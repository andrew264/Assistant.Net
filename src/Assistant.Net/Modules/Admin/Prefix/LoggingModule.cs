using Assistant.Net.Services.Features;
using Assistant.Net.Utilities.Ui;
using Discord;
using Discord.Commands;

namespace Assistant.Net.Modules.Admin.Prefix;

public class LoggingModule(LoggingConfigService loggingConfigService) : ModuleBase<SocketCommandContext>
{
    [Command("logging")]
    [Alias("logconfig", "logs")]
    [Summary("Opens the logging configuration dashboard.")]
    [RequireUserPermission(GuildPermission.Administrator)]
    [RequireContext(ContextType.Guild)]
    public async Task LoggingCommandAsync()
    {
        var configs = await loggingConfigService.GetAllLogConfigsAsync(Context.Guild.Id).ConfigureAwait(false);
        var components = LoggingUiBuilder.BuildDashboard(configs);

        await ReplyAsync(components: components, flags: MessageFlags.ComponentsV2).ConfigureAwait(false);
    }
}