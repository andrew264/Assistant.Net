using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Assistant.Net.Services.Features;
using Assistant.Net.Utilities.Ui;
using Discord;
using Discord.Interactions;

namespace Assistant.Net.Modules.Admin.Interaction;

[RequireContext(ContextType.Guild)]
public class LoggingInteractionModule(LoggingConfigService configService)
    : InteractionModuleBase<SocketInteractionContext>
{
    public enum LoggingDeleteDelay
    {
        [ChoiceDisplay("Permanent (No Auto-Delete)")]
        Permanent = 0,
        [ChoiceDisplay("1 Hour")] OneHour = 3_600_000,
        [ChoiceDisplay("12 Hours")] TwelveHours = 43_200_000,

        [ChoiceDisplay("24 Hours")] [EnumOption(IsDefault = true)]
        OneDay = 86_400_000,
        [ChoiceDisplay("1 Week")] OneWeek = 604_800_000
    }

    [ComponentInteraction(LoggingUiBuilder.IdConfigOpen + ":*")]
    [RequireUserPermission(GuildPermission.Administrator)]
    public async Task HandleConfigOpenButton(string typeStr)
    {
        if (!Enum.TryParse<LogType>(typeStr, out var logType)) return;

        var config = await configService.GetLogConfigAsync(Context.Guild.Id, logType).ConfigureAwait(false);

        var currentDelay = (LoggingDeleteDelay)config.DeleteDelayMs;

        var currentChannel = config.ChannelId.HasValue
            ? Context.Guild.GetChannel(config.ChannelId.Value)
            : null;

        var modal = new LoggingSettingsModal
        {
            Title = $"{typeStr} Logging",
            Channel = currentChannel != null ? [currentChannel] : null,
            IsEnabled = config.IsEnabled,
            Delay = Enum.IsDefined(currentDelay) ? currentDelay : LoggingDeleteDelay.OneDay
        };

        await RespondWithModalAsync($"log:modal:cfg:{typeStr}", modal).ConfigureAwait(false);
    }

    [ComponentInteraction(LoggingUiBuilder.IdConfigToggle + ":*")]
    [RequireUserPermission(GuildPermission.Administrator)]
    public async Task HandleConfigToggleButton(string typeStr)
    {
        if (!Enum.TryParse<LogType>(typeStr, out var logType)) return;

        var config = await configService.GetLogConfigAsync(Context.Guild.Id, logType).ConfigureAwait(false);
        if (!config.IsEnabled && !config.ChannelId.HasValue)
        {
            await RespondAsync("⚠️ Select a log channel in Configure before enabling this module.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        await DeferAsync().ConfigureAwait(false);

        var updatedConfig = new LogChannelConfig
        {
            IsEnabled = !config.IsEnabled,
            ChannelId = config.ChannelId,
            DeleteDelayMs = config.DeleteDelayMs
        };
        await configService.UpdateLogConfigAsync(Context.Guild.Id, logType, updatedConfig).ConfigureAwait(false);
        await RefreshDashboardAsync().ConfigureAwait(false);
    }

    [ComponentInteraction(LoggingUiBuilder.IdConfigClear + ":*")]
    [RequireUserPermission(GuildPermission.Administrator)]
    public async Task HandleConfigClearButton(string typeStr)
    {
        if (!Enum.TryParse<LogType>(typeStr, out var logType)) return;

        await DeferAsync().ConfigureAwait(false);

        var config = await configService.GetLogConfigAsync(Context.Guild.Id, logType).ConfigureAwait(false);
        var updatedConfig = new LogChannelConfig
        {
            IsEnabled = false,
            ChannelId = null,
            DeleteDelayMs = config.DeleteDelayMs
        };
        await configService.UpdateLogConfigAsync(Context.Guild.Id, logType, updatedConfig).ConfigureAwait(false);
        await RefreshDashboardAsync().ConfigureAwait(false);
    }

    [ModalInteraction("log:modal:cfg:*")]
    [RequireUserPermission(GuildPermission.Administrator)]
    public async Task HandleConfigModalSubmit(string typeStr, LoggingSettingsModal modal)
    {
        if (!Enum.TryParse<LogType>(typeStr, out var logType)) return;

        await DeferAsync(true).ConfigureAwait(false);

        ulong? newChannelId = null;
        if (modal.Channel is { Length: > 0 })
        {
            var channel = modal.Channel[0];
            if (channel is not ITextChannel textChannel)
            {
                await FollowupAsync("❌ The selected channel is invalid or not a text channel.", ephemeral: true)
                    .ConfigureAwait(false);
                return;
            }

            var botUser = Context.Guild.CurrentUser;
            var perms = botUser.GetPermissions(textChannel);
            if (!perms.SendMessages || !perms.EmbedLinks || !perms.ViewChannel)
            {
                await FollowupAsync(
                    $"❌ I lack necessary permissions in {textChannel.Mention}.\nI need: `View Channel`, `Send Messages`, `Embed Links`.",
                    ephemeral: true).ConfigureAwait(false);
                return;
            }

            newChannelId = textChannel.Id;
        }

        if (modal.IsEnabled && newChannelId == null)
        {
            await FollowupAsync("⚠️ You must select a Log Channel if you want to enable this module.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        if (!Enum.IsDefined(modal.Delay))
        {
            await FollowupAsync("❌ Invalid delay value.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var updatedConfig = new LogChannelConfig
        {
            IsEnabled = modal.IsEnabled,
            ChannelId = newChannelId,
            DeleteDelayMs = (int)modal.Delay
        };
        await configService.UpdateLogConfigAsync(Context.Guild.Id, logType, updatedConfig).ConfigureAwait(false);

        await RefreshDashboardAsync().ConfigureAwait(false);
    }

    private async Task RefreshDashboardAsync()
    {
        var allConfigs = await configService.GetAllLogConfigsAsync(Context.Guild.Id).ConfigureAwait(false);
        var components = LoggingUiBuilder.BuildDashboard(allConfigs);

        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Components = components;
            msg.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    public class LoggingSettingsModal : IModal
    {
        [RequiredInput(false)]
        [ModalChannelSelect("channel_id")]
        public IChannel[]? Channel { get; set; }

        [ModalCheckbox("is_enabled")]
        [InputLabel("Enable this logging module")]
        public bool IsEnabled { get; set; }

        [RequiredInput]
        [ModalRadioGroup("delay")]
        public LoggingDeleteDelay Delay { get; set; }

        public string Title { get; set; } = "Logging Configuration";
    }
}