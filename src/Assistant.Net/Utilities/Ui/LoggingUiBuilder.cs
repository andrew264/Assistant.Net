using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Discord;

namespace Assistant.Net.Utilities.Ui;

public static class LoggingUiBuilder
{
    public const string IdConfigOpen = "log:cfg:open";
    public const string IdConfigToggle = "log:cfg:toggle";
    public const string IdConfigClear = "log:cfg:clear";

    public static MessageComponent BuildDashboard(GuildLoggingSettings settings)
    {
        var container = new ContainerBuilder();
        container.WithTextDisplay(new TextDisplayBuilder("# Logging Configuration"));
        container.WithSeparator();

        foreach (var logType in Enum.GetValues<LogType>())
        {
            var config = settings.Get(logType);
            var typeStr = logType.ToString();
            var emoji = GetLogTypeEmoji(logType);
            var statusEmoji = config.IsEnabled ? "✅" : "❌";
            var statusText = config.IsEnabled ? "Enabled" : "Disabled";

            var delayText = config.DeleteDelayMs <= 0 ? "Permanent" : FormatDuration(config.DeleteDelayMs);
            var channelText = config.ChannelId.HasValue ? $"<#{config.ChannelId}>" : "Not Set";

            var section = new SectionBuilder()
                .AddComponent(new TextDisplayBuilder($"### {emoji} {typeStr} Logging"))
                .AddComponent(new TextDisplayBuilder(
                    $"**Status:** {statusEmoji} {statusText} | **Channel:** {channelText} | **Auto-Delete:** {delayText}"))
                .WithAccessory(new OverflowMenuBuilder()
                    .WithGroup(group => group
                        .WithLabel("Logging")
                        .WithMenuActionItem("Configure", $"{IdConfigOpen}:{typeStr}",
                            emote: new Emoji("⚙️"))
                        .WithMenuActionItem(config.IsEnabled ? "Disable" : "Enable",
                            $"{IdConfigToggle}:{typeStr}",
                            emote: new Emoji(config.IsEnabled ? "⏸️" : "▶️"),
                            isDisabled: !config.IsEnabled && !config.ChannelId.HasValue))
                    .WithGroup(group => group
                        .WithLabel("Danger Zone")
                        .WithMenuActionItem("Clear Channel", $"{IdConfigClear}:{typeStr}",
                            MenuActionItemStyle.Danger, emote: new Emoji("🗑️"),
                            isDisabled: !config.ChannelId.HasValue)));

            container.WithSection(section);
            container.WithSeparator();
        }

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    private static string GetLogTypeEmoji(LogType type) => type switch
    {
        LogType.Message => "💬",
        LogType.Voice => "🎙️",
        LogType.User => "👤",
        LogType.Presence => "🟢",
        _ => "❓"
    };

    private static string FormatDuration(int ms)
    {
        var span = TimeSpan.FromMilliseconds(ms);
        if (span.TotalDays >= 1) return $"{span.TotalDays:F1} days";
        if (span.TotalHours >= 1) return $"{span.TotalHours:F1} hours";
        if (span.TotalMinutes >= 1) return $"{span.TotalMinutes:F0} mins";
        return $"{span.TotalSeconds:F0} seconds";
    }
}